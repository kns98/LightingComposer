// -----------------------------------------------------------------------------
// File: Scene/MotionScript/MotionScriptParser.cs
// Purpose: Lexer and type-checking parser for the motion script language.
//
// Parses cast entries, typed subroutine definitions, and move/rotate/scale
// primitives into a checked MotionScriptProgram. All type errors, unknown
// names, bad windows, and recursive calls fail here with line numbers, so
// the expander only handles scene resolution and sampling.
// -----------------------------------------------------------------------------

using System.Text;

namespace LightingShowcase.SceneGraph;

/// <summary>Parses motion script text into a type-checked program.</summary>
public static class MotionScriptParser
{
    private enum TokenKind
    {
        Ident,
        Number,
        String,
        LParen,
        RParen,
        Comma,
        Dot,
        Equals,
        Colon,
        Minus,
        EndOfInput
    }

    private sealed record Token(TokenKind Kind, string Text, double Number, string Unit, int Line);

    /// <summary>Parses and type-checks the given script text.</summary>
    public static MotionScriptProgram Parse(string text)
    {
        if (text == null) throw new ArgumentNullException(nameof(text));
        List<Token> tokens = Tokenize(text);
        Parser parser = new(tokens);
        MotionScriptProgram program = parser.ParseProgram();
        return new Checker(program).Check();
    }

    /// <summary>Splits script text into tokens, tracking line numbers.</summary>
    private static List<Token> Tokenize(string text)
    {
        List<Token> tokens = new();
        int line = 1;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\n')
            {
                line++;
                i++;
            }
            else if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '#')
            {
                while (i < text.Length && text[i] != '\n')
                    i++;
            }
            else if (c == '"')
            {
                int stringLine = line;
                StringBuilder builder = new();
                i++;
                bool closed = false;
                while (i < text.Length)
                {
                    char d = text[i];
                    if (d == '\n')
                        throw new MotionScriptException(stringLine, "Unterminated string literal.");
                    if (d == '\\' && i + 1 < text.Length && (text[i + 1] == '"' || text[i + 1] == '\\'))
                    {
                        builder.Append(text[i + 1]);
                        i += 2;
                    }
                    else if (d == '"')
                    {
                        closed = true;
                        i++;
                        break;
                    }
                    else
                    {
                        builder.Append(d);
                        i++;
                    }
                }
                if (!closed)
                    throw new MotionScriptException(stringLine, "Unterminated string literal.");
                tokens.Add(new Token(TokenKind.String, builder.ToString(), 0, string.Empty, stringLine));
            }
            else if (char.IsDigit(c) || (c == '-' && i + 1 < text.Length && char.IsDigit(text[i + 1])))
            {
                int numberLine = line;
                int start = i;
                if (text[i] == '-')
                    i++;
                while (i < text.Length && char.IsDigit(text[i]))
                    i++;
                if (i < text.Length && text[i] == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1]))
                {
                    i++;
                    while (i < text.Length && char.IsDigit(text[i]))
                        i++;
                }
                if (i < text.Length && (text[i] == 'e' || text[i] == 'E'))
                {
                    int mark = i;
                    i++;
                    if (i < text.Length && (text[i] == '+' || text[i] == '-'))
                        i++;
                    if (i < text.Length && char.IsDigit(text[i]))
                    {
                        while (i < text.Length && char.IsDigit(text[i]))
                            i++;
                    }
                    else
                    {
                        i = mark;
                    }
                }
                int unitStart = i;
                while (i < text.Length && char.IsLetter(text[i]))
                    i++;
                string unit = text.Substring(unitStart, i - unitStart);
                if (unit.Length > 0 && unit != "s" && unit != "deg")
                    throw new MotionScriptException(numberLine, $"Unknown unit '{unit}' (expected 's' or 'deg').");
                string digits = text.Substring(start, unitStart - start);
                if (!double.TryParse(digits, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value)
                    || !double.IsFinite(value))
                    throw new MotionScriptException(numberLine, $"Invalid number '{digits}'.");
                tokens.Add(new Token(TokenKind.Number, digits, value, unit, numberLine));
            }
            else if (char.IsLetter(c) || c == '_')
            {
                int start = i;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                    i++;
                tokens.Add(new Token(TokenKind.Ident, text.Substring(start, i - start), 0, string.Empty, line));
            }
            else
            {
                TokenKind? kind = c switch
                {
                    '(' => TokenKind.LParen,
                    ')' => TokenKind.RParen,
                    ',' => TokenKind.Comma,
                    '.' => TokenKind.Dot,
                    '=' => TokenKind.Equals,
                    ':' => TokenKind.Colon,
                    '-' => TokenKind.Minus,
                    _ => null
                };
                if (kind == null)
                    throw new MotionScriptException(line, $"Unexpected character '{c}'.");
                tokens.Add(new Token(kind.Value, c.ToString(), 0, string.Empty, line));
                i++;
            }
        }
        tokens.Add(new Token(TokenKind.EndOfInput, string.Empty, 0, string.Empty, line));
        return tokens;
    }

    /// <summary>Recursive-descent parser producing an unchecked program.</summary>
    private sealed class Parser
    {
        private readonly List<Token> tokens;
        private int position;

        public Parser(List<Token> tokens)
        {
            this.tokens = tokens;
        }

        public MotionScriptProgram ParseProgram()
        {
            ExpectIdent("motion");
            Token name = Expect(TokenKind.String, "a scene name in quotes");
            ExpectIdent("duration");
            Token duration = Expect(TokenKind.Number, "a duration such as 30s");
            double durationSeconds = duration.Unit == "s" || duration.Unit == string.Empty
                ? duration.Number
                : throw new MotionScriptException(duration.Line, "Duration must be in seconds.");
            if (!(durationSeconds > 0))
                throw new MotionScriptException(duration.Line, "Duration must be greater than zero.");

            ExpectIdent("cast");
            List<MotionScriptCastEntry> cast = new();
            while (!IsIdent("end"))
            {
                Token kind = Expect(TokenKind.Ident, "'rig', 'prop', or 'end'");
                if (kind.Text != "rig" && kind.Text != "prop")
                    throw new MotionScriptException(kind.Line, $"Expected 'rig', 'prop', or 'end' but found '{kind.Text}'.");
                Token alias = Expect(TokenKind.Ident, "a cast alias");
                Token sceneName = Expect(TokenKind.String, "a scene group name in quotes");
                if (string.IsNullOrWhiteSpace(sceneName.Text))
                    throw new MotionScriptException(sceneName.Line, "Scene group names must not be empty.");
                cast.Add(new MotionScriptCastEntry(kind.Text == "rig", alias.Text, sceneName.Text, kind.Line));
            }
            ExpectIdent("end");

            List<MotionScriptSub> subs = new();
            List<MotionScriptStatement> body = new();
            while (Peek().Kind != TokenKind.EndOfInput)
            {
                if (IsIdent("sub"))
                    subs.Add(ParseSub());
                else
                    body.Add(ParseStatement());
            }

            return new MotionScriptProgram(name.Text, durationSeconds, cast, subs, body);
        }

        private MotionScriptSub ParseSub()
        {
            Token keyword = ExpectIdent("sub");
            Token name = Expect(TokenKind.Ident, "a subroutine name");
            Expect(TokenKind.LParen, "'('");
            List<MotionScriptParam> parameters = new();
            if (!Check(TokenKind.RParen))
            {
                do
                {
                    Token paramName = Expect(TokenKind.Ident, "a parameter name");
                    Expect(TokenKind.Colon, "':'");
                    Token typeName = Expect(TokenKind.Ident, "a type name");
                    MotionScriptType? type = MotionScriptModel.ParseTypeName(typeName.Text);
                    if (type == null)
                        throw new MotionScriptException(typeName.Line, $"Unknown type '{typeName.Text}'.");
                    MotionScriptValue? def = null;
                    if (Match(TokenKind.Equals))
                        def = ParseLiteral(type.Value, paramName.Line);
                    parameters.Add(new MotionScriptParam(paramName.Text, type.Value, def, paramName.Line));
                } while (Match(TokenKind.Comma));
            }
            Expect(TokenKind.RParen, "')'");
            List<MotionScriptStatement> body = new();
            while (!IsIdent("end"))
                body.Add(ParseStatement());
            ExpectIdent("end");
            return new MotionScriptSub(name.Text, parameters, body, keyword.Line);
        }

        private MotionScriptStatement ParseStatement()
        {
            Token token = Peek();
            if (token.Kind == TokenKind.Ident)
            {
                if (token.Text == "call")
                    return ParseCall();
                if (token.Text == "move" || token.Text == "rotate" || token.Text == "scale")
                    return ParsePrimitive();
            }
            throw new MotionScriptException(token.Line, $"Expected 'move', 'rotate', 'scale', 'call', or 'sub' but found '{Describe(token)}'.");
        }

        private MotionPrimitiveStatement ParsePrimitive()
        {
            Token keyword = Expect(TokenKind.Ident, "a primitive");
            MotionPrimitiveKind kind = keyword.Text switch
            {
                "move" => MotionPrimitiveKind.Move,
                "rotate" => MotionPrimitiveKind.Rotate,
                "scale" => MotionPrimitiveKind.Scale,
                _ => throw new MotionScriptException(keyword.Line, $"Unknown primitive '{keyword.Text}'.")
            };
            MotionScriptTarget target = ParseTarget();
            Token mode = Expect(TokenKind.Ident, "'to' or 'by'");
            if (mode.Text != "to" && mode.Text != "by")
                throw new MotionScriptException(mode.Line, $"Expected 'to' or 'by' but found '{mode.Text}'.");
            MotionScriptValue value = ParseTupleOrName();
            MotionScriptWindow window = ParseWindow();
            bool linear = false;
            bool back = false;
            while (Peek().Kind == TokenKind.Ident && (Peek().Text == "linear" || Peek().Text == "back"))
            {
                Token modifier = Next();
                if (modifier.Text == "linear")
                    linear = true;
                else
                    back = true;
            }
            return new MotionPrimitiveStatement(kind, target, mode.Text == "to" ? MotionMoveMode.To : MotionMoveMode.By, value, window, linear, back, keyword.Line);
        }

        private MotionCallStatement ParseCall()
        {
            Token keyword = ExpectIdent("call");
            Token name = Expect(TokenKind.Ident, "a subroutine name");
            Expect(TokenKind.LParen, "'('");
            List<MotionScriptValue> positional = new();
            List<KeyValuePair<string, MotionScriptValue>> named = new();
            if (!Check(TokenKind.RParen))
            {
                do
                {
                    if (Peek().Kind == TokenKind.Ident && Peek(1).Kind == TokenKind.Equals)
                    {
                        Token argName = Next();
                        Expect(TokenKind.Equals, "'='");
                        named.Add(new KeyValuePair<string, MotionScriptValue>(argName.Text, ParseArgValue()));
                    }
                    else
                    {
                        if (named.Count > 0)
                            throw new MotionScriptException(Peek().Line, "Positional arguments must come before named arguments.");
                        positional.Add(ParseArgValue());
                    }
                } while (Match(TokenKind.Comma));
            }
            Expect(TokenKind.RParen, "')'");
            return new MotionCallStatement(name.Text, positional, named, keyword.Line);
        }

        private MotionScriptTarget ParseTarget()
        {
            Token first = Expect(TokenKind.Ident, "a target such as ball or passer.root");
            List<string> path = new() { first.Text };
            while (Match(TokenKind.Dot))
                path.Add(Expect(TokenKind.Ident, "a member name").Text);
            return new MotionScriptTarget(path, first.Line);
        }

        private MotionScriptValue ParseTupleOrName()
        {
            if (Check(TokenKind.LParen))
                return ParseTupleLiteral();
            Token name = Expect(TokenKind.Ident, "a (x, y, z) tuple or parameter name");
            return new MotionParamRef(name.Text, Negated: false, name.Line);
        }

        private MotionTupleValue ParseTupleLiteral()
        {
            Token open = Expect(TokenKind.LParen, "'('");
            MotionScriptValue x = ParseComponent();
            Expect(TokenKind.Comma, "','");
            MotionScriptValue y = ParseComponent();
            Expect(TokenKind.Comma, "','");
            MotionScriptValue z = ParseComponent();
            Expect(TokenKind.RParen, "')'");
            // Tuple flavor is fixed during type checking from the expected type.
            return new MotionTupleValue(MotionScriptType.Pos, x, y, z, open.Line);
        }

        private MotionScriptValue ParseComponent()
        {
            bool negated = Match(TokenKind.Minus);
            Token token = Peek();
            if (token.Kind == TokenKind.Number)
            {
                Next();
                double value = negated ? -token.Number : token.Number;
                int line = token.Line;
                return token.Unit switch
                {
                    "s" => new MotionTimeValue(value, line),
                    "deg" => new MotionAngleValue(value * MotionScriptModel.DegreesToRadians, line),
                    _ => new MotionNumValue(value, line)
                };
            }
            if (token.Kind == TokenKind.Ident)
            {
                Next();
                return new MotionParamRef(token.Text, negated, token.Line);
            }
            throw new MotionScriptException(token.Line, "Expected a number or parameter name in the tuple.");
        }

        private MotionScriptValue ParseArgValue()
        {
            Token token = Peek();
            if (token.Kind == TokenKind.LParen)
                return ParseTupleLiteral();
            if (token.Kind == TokenKind.Number)
            {
                Next();
                return token.Unit switch
                {
                    "s" => new MotionTimeValue(token.Number, token.Line),
                    "deg" => new MotionAngleValue(token.Number * MotionScriptModel.DegreesToRadians, token.Line),
                    _ => new MotionNumValue(token.Number, token.Line)
                };
            }
            if (token.Kind == TokenKind.Ident)
            {
                MotionScriptTarget target = ParseTarget();
                // Single names may be parameters; dotted paths are always targets.
                // The checker classifies single names from scope.
                return new MotionTargetValue(target, target.Line);
            }
            throw new MotionScriptException(token.Line, "Expected a number, name, target, or (x, y, z) tuple.");
        }

        private MotionScriptValue ParseLiteral(MotionScriptType expected, int line)
        {
            Token token = Peek();
            if (token.Kind == TokenKind.LParen)
            {
                if (expected != MotionScriptType.Pos && expected != MotionScriptType.Rot && expected != MotionScriptType.Scl)
                    throw new MotionScriptException(token.Line, $"Only pos, rot, and scl parameters take tuple defaults.");
                return ParseTupleLiteral();
            }
            if (token.Kind == TokenKind.Number)
            {
                Next();
                if (expected is MotionScriptType.Rig or MotionScriptType.Prop or MotionScriptType.Joint
                    or MotionScriptType.Pos or MotionScriptType.Rot or MotionScriptType.Scl)
                    throw new MotionScriptException(token.Line, $"Type '{expected}' has no literal form and cannot have a default.");
                return token.Unit switch
                {
                    "s" => new MotionTimeValue(token.Number, token.Line),
                    "deg" => new MotionAngleValue(token.Number * MotionScriptModel.DegreesToRadians, token.Line),
                    _ => new MotionNumValue(token.Number, token.Line)
                };
            }
            throw new MotionScriptException(token.Line, "Parameter defaults must be literals.");
        }

        private MotionScriptWindow ParseWindow()
        {
            Token token = Expect(TokenKind.Ident, "'from' or 'at'");
            if (token.Text == "at")
                return new MotionScriptWindow(ParseTimeExpression(), null, token.Line);
            if (token.Text != "from")
                throw new MotionScriptException(token.Line, $"Expected 'from' or 'at' but found '{token.Text}'.");
            MotionScriptValue start = ParseTimeExpression();
            ExpectIdent("to");
            MotionScriptValue end = ParseTimeExpression();
            return new MotionScriptWindow(start, end, token.Line);
        }

        private MotionScriptValue ParseTimeExpression()
        {
            Token token = Peek();
            if (token.Kind == TokenKind.Number)
            {
                Next();
                return token.Unit switch
                {
                    "s" => new MotionTimeValue(token.Number, token.Line),
                    "deg" => throw new MotionScriptException(token.Line, "Time expressions take seconds, not degrees."),
                    _ => new MotionNumValue(token.Number, token.Line)
                };
            }
            if (token.Kind == TokenKind.Ident)
            {
                Next();
                return new MotionParamRef(token.Text, Negated: false, token.Line);
            }
            throw new MotionScriptException(token.Line, "Expected a timestamp such as 3.5s.");
        }

        private Token Peek(int offset = 0) => tokens[Math.Min(position + offset, tokens.Count - 1)];

        private Token Next()
        {
            Token token = Peek();
            if (token.Kind != TokenKind.EndOfInput)
                position++;
            return token;
        }

        private bool Check(TokenKind kind) => Peek().Kind == kind;

        private bool Match(TokenKind kind)
        {
            if (!Check(kind))
                return false;
            position++;
            return true;
        }

        private bool IsIdent(string text)
        {
            Token token = Peek();
            return token.Kind == TokenKind.Ident && token.Text == text;
        }

        private Token ExpectIdent(string text)
        {
            Token token = Peek();
            if (token.Kind != TokenKind.Ident || token.Text != text)
                throw new MotionScriptException(token.Line, $"Expected '{text}' but found '{Describe(token)}'.");
            position++;
            return token;
        }

        private Token Expect(TokenKind kind, string what)
        {
            Token token = Peek();
            if (token.Kind != kind)
                throw new MotionScriptException(token.Line, $"Expected {what} but found '{Describe(token)}'.");
            position++;
            return token;
        }

        private static string Describe(Token token) => token.Kind switch
        {
            TokenKind.EndOfInput => "end of script",
            TokenKind.Ident => token.Text,
            TokenKind.String => "\"" + token.Text + "\"",
            TokenKind.Number => token.Text,
            _ => token.Text
        };
    }

    /// <summary>Type checker resolving names and validating calls, windows, and tuples.</summary>
    private sealed class Checker
    {
        private static readonly HashSet<string> RigParts = new(StringComparer.OrdinalIgnoreCase)
        {
            "thigh", "shin", "boot", "upperarm", "forearm", "hand"
        };

        private readonly MotionScriptProgram program;
        private readonly Dictionary<string, MotionScriptCastEntry> cast;
        private readonly Dictionary<string, MotionScriptSub> subs;

        public Checker(MotionScriptProgram program)
        {
            this.program = program;
            cast = new Dictionary<string, MotionScriptCastEntry>(StringComparer.Ordinal);
            subs = new Dictionary<string, MotionScriptSub>(StringComparer.Ordinal);
        }

        public MotionScriptProgram Check()
        {
            foreach (MotionScriptCastEntry entry in program.Cast)
            {
                if (entry.Alias == "end" || entry.Alias == "sub" || entry.Alias == "call")
                    throw new MotionScriptException(entry.Line, $"Cast alias '{entry.Alias}' is reserved.");
                if (!cast.TryAdd(entry.Alias, entry))
                    throw new MotionScriptException(entry.Line, $"Duplicate cast alias '{entry.Alias}'.");
            }
            foreach (MotionScriptSub sub in program.Subs)
            {
                if (!subs.TryAdd(sub.Name, sub))
                    throw new MotionScriptException(sub.Line, $"Duplicate subroutine '{sub.Name}'.");
                HashSet<string> names = new(StringComparer.Ordinal);
                foreach (MotionScriptParam param in sub.Params)
                {
                    if (!names.Add(param.Name))
                        throw new MotionScriptException(param.Line, $"Duplicate parameter '{param.Name}' in sub '{sub.Name}'.");
                }
            }
            CheckForRecursion();
            List<MotionScriptSub> typedSubs = program.Subs
                .Select(sub => sub with { Params = sub.Params.Select(CheckParam).ToList() })
                .ToList();
            subs.Clear();
            foreach (MotionScriptSub sub in typedSubs)
                subs[sub.Name] = sub;
            List<MotionScriptSub> checkedSubs = typedSubs
                .Select(sub => sub with { Body = sub.Body.Select(stmt => CheckStatement(stmt, sub)).ToList() })
                .ToList();
            subs.Clear();
            foreach (MotionScriptSub sub in checkedSubs)
                subs[sub.Name] = sub;
            List<MotionScriptStatement> checkedBody = program.Body
                .Select(stmt => CheckStatement(stmt, null))
                .ToList();
            return program with { Subs = checkedSubs, Body = checkedBody };
        }

        private MotionScriptParam CheckParam(MotionScriptParam param)
        {
            if (param.Default == null)
                return param;
            MotionScriptValue def = param.Default;
            if (def is MotionTupleValue tuple)
            {
                if (param.Type is not (MotionScriptType.Pos or MotionScriptType.Rot or MotionScriptType.Scl))
                    throw new MotionScriptException(def.Line, $"Parameter '{param.Name}' of type '{param.Type}' cannot take a tuple default.");
                foreach (MotionScriptValue component in new[] { tuple.X, tuple.Y, tuple.Z })
                {
                    if (component is MotionParamRef)
                        throw new MotionScriptException(component.Line, "Parameter defaults must be literals.");
                }
                MotionScriptType componentType = MotionScriptModel.ComponentType(param.Type);
                MotionTupleValue coerced = tuple with
                {
                    TupleType = param.Type,
                    Type = param.Type,
                    X = CoerceScalar(tuple.X, componentType, $"default of parameter '{param.Name}'"),
                    Y = CoerceScalar(tuple.Y, componentType, $"default of parameter '{param.Name}'"),
                    Z = CoerceScalar(tuple.Z, componentType, $"default of parameter '{param.Name}'")
                };
                return param with { Default = coerced };
            }
            if (def is MotionParamRef)
                throw new MotionScriptException(def.Line, "Parameter defaults must be literals.");
            return param with { Default = CoerceScalar(def, param.Type, $"default of parameter '{param.Name}'") };
        }

        private MotionScriptStatement CheckStatement(MotionScriptStatement statement, MotionScriptSub? scope)
        {
            return statement switch
            {
                MotionPrimitiveStatement primitive => CheckPrimitive(primitive, scope),
                MotionCallStatement call => CheckCall(call, scope),
                _ => throw new MotionScriptException(statement.Line, "Unknown statement.")
            };
        }

        private MotionPrimitiveStatement CheckPrimitive(MotionPrimitiveStatement primitive, MotionScriptSub? scope)
        {
            MotionScriptType expected = MotionScriptModel.TupleTypeFor(primitive.Kind);
            MotionScriptValue value = CheckTupleValue(primitive.Value, expected, scope);
            MotionScriptTarget target = CheckTarget(primitive.Target, scope, primitive.Line, forPrimitive: true);
            MotionScriptWindow window = CheckWindow(primitive.Window, scope);
            if (primitive.Mode == MotionMoveMode.By && window.IsSnap && primitive.Back)
                throw new MotionScriptException(primitive.Line, "A returning ('back') excursion needs a range; plain 'by' with 'at' is a step change.");
            if (primitive.Mode == MotionMoveMode.To && primitive.Back)
                throw new MotionScriptException(primitive.Line, "Only 'by' moves take 'back'; 'to' anchors always stay.");
            return primitive with { Target = target, Value = value, Window = window };
        }

        private MotionCallStatement CheckCall(MotionCallStatement call, MotionScriptSub? scope)
        {
            if (!subs.TryGetValue(call.Sub, out MotionScriptSub? sub) || sub == null)
                throw new MotionScriptException(call.Line, $"Unknown subroutine '{call.Sub}'.");
            if (call.Positional.Count > sub.Params.Count)
                throw new MotionScriptException(call.Line, $"Sub '{call.Sub}' takes {sub.Params.Count} parameters but got {call.Positional.Count} positional arguments.");
            HashSet<string> seen = new(StringComparer.Ordinal);
            List<MotionScriptValue> positional = new();
            for (int i = 0; i < call.Positional.Count; i++)
            {
                MotionScriptParam param = sub.Params[i];
                if (!seen.Add(param.Name))
                    throw new MotionScriptException(call.Line, $"Duplicate argument '{param.Name}'.");
                positional.Add(CheckArg(call.Positional[i], param, scope));
            }
            List<KeyValuePair<string, MotionScriptValue>> named = new();
            foreach ((string name, MotionScriptValue value) in call.Named)
            {
                MotionScriptParam? param = sub.Params.FirstOrDefault(p => p.Name == name);
                if (param == null)
                    throw new MotionScriptException(call.Line, $"Sub '{call.Sub}' has no parameter '{name}'.");
                if (!seen.Add(name))
                    throw new MotionScriptException(call.Line, $"Duplicate argument '{name}'.");
                named.Add(new KeyValuePair<string, MotionScriptValue>(name, CheckArg(value, param, scope)));
            }
            foreach (MotionScriptParam param in sub.Params)
            {
                if (!seen.Contains(param.Name) && param.Default == null)
                    throw new MotionScriptException(call.Line, $"Sub '{call.Sub}' is missing required argument '{param.Name}'.");
            }
            return call with { Positional = positional, Named = named };
        }

        private MotionScriptValue CheckArg(MotionScriptValue value, MotionScriptParam param, MotionScriptSub? scope)
        {
            // Single names in argument position may be parameters; params shadow cast aliases.
            if (value is MotionTargetValue candidate
                && candidate.Target.Path.Count == 1
                && LookupParamType(candidate.Target.Path[0], scope) != null)
                value = new MotionParamRef(candidate.Target.Path[0], Negated: false, value.Line);
            return param.Type switch
            {
                MotionScriptType.Time or MotionScriptType.Angle or MotionScriptType.Dist or MotionScriptType.Num
                    => CheckScalar(value, param.Type, scope, $"argument '{param.Name}'"),
                MotionScriptType.Pos or MotionScriptType.Rot or MotionScriptType.Scl
                    => CheckTupleValue(value, param.Type, scope),
                MotionScriptType.Rig or MotionScriptType.Prop or MotionScriptType.Joint
                    => CheckTargetArg(value, param, scope),
                _ => throw new MotionScriptException(value.Line, $"Unsupported parameter type '{param.Type}'.")
            };
        }

        private MotionScriptValue CheckTargetArg(MotionScriptValue value, MotionScriptParam param, MotionScriptSub? scope)
        {
            if (value is not MotionTargetValue targetValue)
                throw new MotionScriptException(value.Line, $"Argument '{param.Name}' expects {param.Type} but got {DescribeType(value)}.");
            MotionScriptTarget target = CheckTarget(targetValue.Target, scope, value.Line, forPrimitive: false);
            MotionScriptType actual = TargetType(target, scope);
            if (actual != param.Type)
                throw new MotionScriptException(value.Line, $"Argument '{param.Name}' expects {param.Type} but got {actual} ('{target}').");
            return targetValue with { Target = target, Type = actual };
        }

        private MotionScriptValue CheckScalar(MotionScriptValue value, MotionScriptType expected, MotionScriptSub? scope, string what)
        {
            if (value is MotionParamRef paramRef)
            {
                MotionScriptType? actual = LookupParamType(paramRef.Name, scope);
                if (actual == null)
                {
                    if (cast.ContainsKey(paramRef.Name))
                        throw new MotionScriptException(value.Line, $"'{paramRef.Name}' is a cast entry, not a {expected}; {what} needs a value.");
                    throw new MotionScriptException(value.Line, $"Unknown name '{paramRef.Name}' ({KnownNames()}).");
                }
                if (paramRef.Negated && actual is not (MotionScriptType.Angle or MotionScriptType.Dist or MotionScriptType.Num))
                    throw new MotionScriptException(value.Line, $"Only angle, dist, and num values can be negated ('{paramRef.Name}').");
                if (actual != expected)
                    throw new MotionScriptException(value.Line, $"{Capitalize(what)} expects {expected} but '{paramRef.Name}' is {actual}.");
                return paramRef with { Type = actual.Value };
            }
            return CoerceScalar(value, expected, what);
        }

        private static MotionScriptValue CoerceScalar(MotionScriptValue value, MotionScriptType expected, string what)
        {
            if (value is MotionNumValue num)
            {
                return expected switch
                {
                    MotionScriptType.Time => new MotionTimeValue(num.Value, num.Line),
                    MotionScriptType.Angle => new MotionAngleValue(num.Value * MotionScriptModel.DegreesToRadians, num.Line),
                    MotionScriptType.Dist => new MotionDistValue(num.Value, num.Line),
                    MotionScriptType.Num => num,
                    _ => throw new MotionScriptException(value.Line, $"{Capitalize(what)} expects {expected} but got a number.")
                };
            }
            if (value.Type == expected)
                return value;
            throw new MotionScriptException(value.Line, $"{Capitalize(what)} expects {expected} but got {value.Type}.");
        }

        private MotionScriptValue CheckTupleValue(MotionScriptValue value, MotionScriptType expected, MotionScriptSub? scope)
        {
            if (value is MotionParamRef paramRef)
            {
                MotionScriptType? actual = LookupParamType(paramRef.Name, scope);
                if (actual == null)
                {
                    if (cast.ContainsKey(paramRef.Name))
                        throw new MotionScriptException(value.Line, $"'{paramRef.Name}' is a cast entry, not a {expected}.");
                    throw new MotionScriptException(value.Line, $"Unknown name '{paramRef.Name}' ({KnownNames()}).");
                }
                if (paramRef.Negated)
                    throw new MotionScriptException(value.Line, "Whole tuples cannot be negated; negate components instead.");
                if (actual != expected)
                    throw new MotionScriptException(value.Line, $"Expected {expected} but '{paramRef.Name}' is {actual}.");
                return paramRef with { Type = actual.Value };
            }
            if (value is MotionTupleValue tuple)
            {
                MotionScriptType component = MotionScriptModel.ComponentType(expected);
                MotionScriptValue x = CheckComponent(tuple.X, component, scope);
                MotionScriptValue y = CheckComponent(tuple.Y, component, scope);
                MotionScriptValue z = CheckComponent(tuple.Z, component, scope);
                return tuple with { TupleType = expected, Type = expected, X = x, Y = y, Z = z };
            }
            throw new MotionScriptException(value.Line, $"Expected a {expected} tuple or parameter but got {DescribeType(value)}.");
        }

        private MotionScriptValue CheckComponent(MotionScriptValue value, MotionScriptType component, MotionScriptSub? scope)
        {
            if (value is MotionParamRef paramRef)
            {
                MotionScriptType? actual = LookupParamType(paramRef.Name, scope);
                if (actual == null)
                {
                    if (cast.ContainsKey(paramRef.Name))
                        throw new MotionScriptException(value.Line, $"'{paramRef.Name}' is a cast entry, not a {component}.");
                    throw new MotionScriptException(value.Line, $"Unknown name '{paramRef.Name}' ({KnownNames()}).");
                }
                if (paramRef.Negated && actual is not (MotionScriptType.Angle or MotionScriptType.Dist or MotionScriptType.Num))
                    throw new MotionScriptException(value.Line, $"Only angle, dist, and num values can be negated ('{paramRef.Name}').");
                if (actual != component)
                    throw new MotionScriptException(value.Line, $"Tuple component expects {component} but '{paramRef.Name}' is {actual}.");
                return paramRef with { Type = actual.Value };
            }
            return CoerceScalar(value, component, "tuple component");
        }

        private MotionScriptTarget CheckTarget(MotionScriptTarget target, MotionScriptSub? scope, int line, bool forPrimitive)
        {
            string head = target.Path[0];
            bool headIsParam = LookupParamType(head, scope) is MotionScriptType.Rig or MotionScriptType.Prop or MotionScriptType.Joint;
            bool headIsCast = cast.ContainsKey(head);
            if (!headIsParam && !headIsCast)
            {
                MotionScriptType? paramType = LookupParamType(head, scope);
                if (paramType != null)
                    throw new MotionScriptException(line, $"'{head}' is {paramType}, not a rig, prop, or joint.");
                throw new MotionScriptException(line, $"Unknown target '{head}' ({KnownNames()}).");
            }
            if (target.Path.Count > 1)
            {
                bool baseIsRig = headIsParam
                    ? LookupParamType(head, scope) == MotionScriptType.Rig
                    : cast[head].IsRig;
                if (!baseIsRig)
                    throw new MotionScriptException(line, $"Member access is only allowed on rigs ('{head}' is not a rig).");
                CheckRigMemberPath(target);
            }
            if (forPrimitive)
            {
                MotionScriptType type = TargetType(target, scope);
                if (type == MotionScriptType.Rig)
                    throw new MotionScriptException(line, $"Primitive target must be a joint or prop; '{target}' is a rig (did you mean '{target}.root'?).");
            }
            return target;
        }

        private static void CheckRigMemberPath(MotionScriptTarget target)
        {
            IReadOnlyList<string> path = target.Path;
            if (path.Count == 2 && path[1].Equals("root", StringComparison.OrdinalIgnoreCase))
                return;
            if (path.Count == 3
                && (path[1].Equals("near", StringComparison.OrdinalIgnoreCase) || path[1].Equals("far", StringComparison.OrdinalIgnoreCase))
                && RigParts.Contains(path[2]))
                return;
            throw new MotionScriptException(target.Line, $"Unknown rig member '{target}'. Expected root or near|far . thigh|shin|boot|upperarm|forearm|hand.");
        }

        private MotionScriptType TargetType(MotionScriptTarget target, MotionScriptSub? scope)
        {
            if (target.Path.Count > 1)
                return MotionScriptType.Joint;
            MotionScriptType? paramType = LookupParamType(target.Path[0], scope);
            if (paramType != null)
                return paramType.Value;
            return cast[target.Path[0]].IsRig ? MotionScriptType.Rig : MotionScriptType.Prop;
        }

        private MotionScriptWindow CheckWindow(MotionScriptWindow window, MotionScriptSub? scope)
        {
            MotionScriptValue start = CheckScalar(window.Start, MotionScriptType.Time, scope, "window start");
            if (window.IsSnap)
                return window with { Start = start };
            MotionScriptValue end = CheckScalar(window.End!, MotionScriptType.Time, scope, "window end");
            if (start is MotionTimeValue startTime && end is MotionTimeValue endTime && endTime.Seconds <= startTime.Seconds)
                throw new MotionScriptException(window.Line, $"Window end ({endTime.Seconds}s) must be after start ({startTime.Seconds}s).");
            return window with { Start = start, End = end };
        }

        private MotionScriptType? LookupParamType(string name, MotionScriptSub? scope)
        {
            return scope?.Params.FirstOrDefault(p => p.Name == name)?.Type;
        }

        private string KnownNames()
        {
            if (cast.Count == 0)
                return "no cast entries";
            return "cast aliases: " + string.Join(", ", cast.Keys.OrderBy(k => k));
        }

        private static string DescribeType(MotionScriptValue value) => value switch
        {
            MotionTargetValue => "a target",
            MotionTupleValue => "a tuple",
            MotionParamRef paramRef => $"parameter '{paramRef.Name}'",
            _ => value.Type.ToString().ToLowerInvariant()
        };

        private static string Capitalize(string text) =>
            text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

        private void CheckForRecursion()
        {
            foreach (MotionScriptSub sub in program.Subs)
            {
                List<string> chain = new() { sub.Name };
                CheckForRecursionFrom(sub, chain);
            }
        }

        private void CheckForRecursionFrom(MotionScriptSub sub, List<string> chain)
        {
            foreach (MotionCallStatement call in sub.Body.OfType<MotionCallStatement>())
            {
                if (chain.Contains(call.Sub))
                    throw new MotionScriptException(call.Line, $"Recursive sub call detected: {string.Join(" -> ", chain)} -> {call.Sub}.");
                if (subs.TryGetValue(call.Sub, out MotionScriptSub? next) && next != null)
                {
                    chain.Add(call.Sub);
                    CheckForRecursionFrom(next, chain);
                    chain.RemoveAt(chain.Count - 1);
                }
            }
        }
    }
}
