using System.Globalization;
using System.Text;

namespace Vela.Http.Graphql;

/// <summary>
/// Reads an executable GraphQL document (operations and fragments). The number of tokens and the nesting are bounded,
/// so a small request cannot cost much memory or exhaust the stack.
/// </summary>
internal ref struct GraphqlParser
{
    private const int MaximumNesting = 64;

    // A document can use a name many times, and an alias is written again for each item of a list.
    private const int MaximumName = 256;

    private enum Token : byte { End, Punctuator, Spread, Name, Int, Float, String }

    private readonly string _text;
    private readonly GraphqlDocument _document;
    private int _position;
    private int _remainingTokens;
    private int _nesting;

    private Token _kind;
    private int _start;

    // The value of a String token. Other tokens are read from the text.
    private string? _string;
    private int _end;

    // The end of the token before the current one.
    private int _lastEnd;

    // The variables in the arguments of the current field.
    private readonly List<string> _variables = [];

    private GraphqlParser(string text, int maximumTokens)
    {
        _text = text;
        _document = new GraphqlDocument(text);
        _remainingTokens = maximumTokens;
    }

    public static GraphqlDocument Parse(string text, int maximumTokens)
    {
        var parser = new GraphqlParser(text, maximumTokens);
        parser.Next();
        return parser.ParseDocument();
    }

    private GraphqlDocument ParseDocument()
    {
        if (_kind == Token.End)
        {
            throw Error("The document contains no operation.");
        }

        while (_kind != Token.End)
        {
            var location = Location;
            if (Is('{'))
            {
                _document.Operations.Add(new GraphqlOperation(GraphqlOperationKind.Query, null, location) { Selections = ParseSelections() });
                continue;
            }

            if (_kind != Token.Name)
            {
                throw Unexpected("an operation or a fragment");
            }

            switch (Current)
            {
                case "query": ParseOperation(GraphqlOperationKind.Query, location); break;
                case "mutation": ParseOperation(GraphqlOperationKind.Mutation, location); break;
                case "subscription": ParseOperation(GraphqlOperationKind.Subscription, location); break;
                case "fragment": ParseFragment(location); break;
                default: throw Unexpected("an operation or a fragment");
            }
        }

        return _document;
    }

    private void ParseOperation(GraphqlOperationKind kind, GraphqlLocation location)
    {
        Next();
        var operation = new GraphqlOperation(kind, _kind == Token.Name ? TakeName() : null, location);
        if (TryTake('('))
        {
            do
            {
                var start = Location;
                Take('$');
                var name = TakeName();
                Take(':');
                var type = ParseType();
                var initial = default(GraphqlVariableValue);
                if (TryTake('='))
                {
                    var from = _start;
                    var value = ParseValue(isConstant: true);
                    initial = new GraphqlVariableValue(value, _lastEnd - from);
                }

                operation.Variables.Add(new GraphqlVariable(name, type, initial, ParseDirectives(isConstant: true), start));
            }
            while (!TryTake(')'));
        }

        operation.Directives = ParseDirectives(isConstant: false);
        operation.Selections = ParseSelections();
        _document.Operations.Add(operation);
    }

    private void ParseFragment(GraphqlLocation location)
    {
        Next();
        if (_kind == Token.Name && Current is "on")
        {
            throw Error("A fragment cannot be named 'on'.");
        }

        var name = TakeName();
        TakeKeyword("on");
        var fragment = new GraphqlFragment(name, TakeName(), location) { Directives = ParseDirectives(isConstant: false) };
        fragment.Selections = ParseSelections();
        if (!_document.Fragments.TryAdd(name, fragment))
        {
            throw new GraphqlRequestException($"The fragment '{name}' is defined more than once.", location);
        }
    }

    private List<GraphqlSelection> ParseSelections()
    {
        Take('{');
        Enter();
        var selections = new List<GraphqlSelection>();
        do
        {
            selections.Add(ParseSelection());
        }
        while (!TryTake('}'));
        _nesting--;
        return selections;
    }

    private GraphqlSelection ParseSelection()
    {
        var location = Location;
        if (_kind != Token.Spread)
        {
            var key = TakeName();
            var name = TryTake(':') ? TakeName() : key;
            var from = _start;
            _variables.Clear();
            var arguments = ParseArguments(isConstant: false);
            var field = new GraphqlFieldNode(key, name, location)
            {
                Arguments = arguments, ArgumentsSize = arguments.Count == 0 ? 0 : _lastEnd - from, Variables = [.. _variables],
                Directives = ParseDirectives(isConstant: false)
            };
            if (Is('{'))
            {
                field.Selections = ParseSelections();
            }

            return field;
        }

        Next();
        if (_kind == Token.Name && Current is not "on")
        {
            return new GraphqlSpread(TakeName(), location) { Directives = ParseDirectives(isConstant: false) };
        }

        string? on = null;
        if (_kind == Token.Name)
        {
            Next();
            on = TakeName();
        }

        return new GraphqlInlineFragment(on, location) { Directives = ParseDirectives(isConstant: false), Selections = ParseSelections() };
    }

    private List<GraphqlArgument> ParseArguments(bool isConstant)
    {
        if (!TryTake('('))
        {
            return [];
        }

        var arguments = new List<GraphqlArgument>();
        do
        {
            arguments.Add(ParseNamedValue(isConstant));
        }
        while (!TryTake(')'));
        return arguments;
    }

    private GraphqlArgument ParseNamedValue(bool isConstant)
    {
        var location = Location;
        var name = TakeName();
        Take(':');
        return new GraphqlArgument(name, ParseValue(isConstant), location);
    }

    private List<GraphqlDirective> ParseDirectives(bool isConstant)
    {
        if (!Is('@'))
        {
            return [];
        }

        var directives = new List<GraphqlDirective>();
        while (Is('@'))
        {
            var location = Location;
            Next();
            var name = TakeName();
            _document.HasConditions |= name is "skip" or "include";
            directives.Add(new GraphqlDirective(name, ParseArguments(isConstant), location));
        }

        return directives;
    }

    private GraphqlTypeName ParseType()
    {
        Enter();
        string? name = null;
        GraphqlTypeName? item = null;
        if (TryTake('['))
        {
            item = ParseType();
            Take(']');
        }
        else
        {
            name = TakeName();
        }

        _nesting--;
        return new GraphqlTypeName(name, item, TryTake('!'));
    }

    private GraphqlValue ParseValue(bool isConstant)
    {
        var location = Location;
        switch (_kind)
        {
            case Token.Int: return Scalar(GraphqlValueKind.Int);
            case Token.Float: return Scalar(GraphqlValueKind.Float);
            case Token.String:
                var text = _string!;
                Next();
                return new GraphqlValue(GraphqlValueKind.String, text, location);
            case Token.Name:
                return Scalar(Current switch
                {
                    "true" or "false" => GraphqlValueKind.Boolean,
                    "null" => GraphqlValueKind.Null,
                    _ => GraphqlValueKind.Enum
                });
        }

        if (Is('$'))
        {
            if (isConstant)
            {
                throw Error("A default value cannot contain variables.");
            }

            Next();
            var name = TakeName();
            _variables.Add(name);
            return new GraphqlValue(GraphqlValueKind.Variable, name, location);
        }

        Enter();
        GraphqlValue value;
        if (TryTake('['))
        {
            var items = new List<GraphqlValue>();
            while (!TryTake(']'))
            {
                items.Add(ParseValue(isConstant));
            }

            value = new GraphqlValue(GraphqlValueKind.List, "", location) { Items = items };
        }
        else if (TryTake('{'))
        {
            var fields = new List<GraphqlArgument>();
            while (!TryTake('}'))
            {
                fields.Add(ParseNamedValue(isConstant));
            }

            value = new GraphqlValue(GraphqlValueKind.Object, "", location) { Fields = fields };
        }
        else
        {
            throw Unexpected("a value");
        }

        _nesting--;
        return value;
    }

    private GraphqlValue Scalar(GraphqlValueKind kind)
    {
        var value = new GraphqlValue(kind, Current.ToString(), Location);
        Next();
        return value;
    }

    private void Enter()
    {
        if (++_nesting > MaximumNesting)
        {
            throw Error($"The document is nested more than {MaximumNesting} levels.");
        }
    }

    private readonly GraphqlLocation Location => new(_start);
    private readonly ReadOnlySpan<char> Current => _text.AsSpan(_start, _end - _start);
    private readonly bool Is(char punctuator) => _kind == Token.Punctuator && _text[_start] == punctuator;

    private bool TryTake(char punctuator)
    {
        if (!Is(punctuator))
        {
            return false;
        }

        Next();
        return true;
    }

    private void Take(char punctuator)
    {
        if (!TryTake(punctuator))
        {
            throw Unexpected($"'{punctuator}'");
        }
    }

    private void TakeKeyword(string keyword)
    {
        if (_kind != Token.Name || !Current.SequenceEqual(keyword))
        {
            throw Unexpected($"'{keyword}'");
        }

        Next();
    }

    private string TakeName()
    {
        if (_kind != Token.Name)
        {
            throw Unexpected("a name");
        }

        var name = Current.ToString();
        Next();
        return name;
    }

    private readonly GraphqlRequestException Error(string message) => new(message, Location);

    private readonly GraphqlRequestException Unexpected(string expected) => Error(_kind == Token.End
        ? $"Expected {expected}, but the document ends."
        : $"Expected {expected}, but found '{(Current.Length > 40 ? Current[..40] : Current)}'.");

    private void Next()
    {
        _lastEnd = _end;
        SkipIgnored();
        _start = _position;
        _end = _position;
        if (_position == _text.Length)
        {
            _kind = Token.End;
            return;
        }

        if (--_remainingTokens < 0)
        {
            throw Error("The document has too many tokens.");
        }

        var current = _text[_position];
        if (IsNameStart(current))
        {
            _kind = Token.Name;
            do
            {
                _position++;
            }
            while (_position < _text.Length && (IsNameStart(_text[_position]) || char.IsAsciiDigit(_text[_position])));
            if (_position - _start > MaximumName)
            {
                throw Error($"A name has more than {MaximumName} characters.");
            }
        }
        else if (char.IsAsciiDigit(current) || current == '-')
        {
            ReadNumber();
        }
        else if (current == '"')
        {
            _kind = Token.String;
            _string = _text.AsSpan(_position).StartsWith("\"\"\"") ? ReadBlockString() : ReadString();
        }
        else if (current == '.' && _text.AsSpan(_position).StartsWith("..."))
        {
            _kind = Token.Spread;
            _position += 3;
        }
        else if (current is '!' or '$' or '&' or '(' or ')' or ':' or '=' or '@' or '[' or ']' or '{' or '|' or '}')
        {
            _kind = Token.Punctuator;
            _position++;
        }
        else
        {
            throw Error(char.IsControl(current) || char.IsSurrogate(current)
                ? $"Unexpected character U+{(int)current:X4}." : $"Unexpected character '{current}'.");
        }

        _end = _position;
    }

    private void SkipIgnored()
    {
        while (_position < _text.Length)
        {
            var current = _text[_position];
            if (current is ' ' or '\t' or '\r' or '\n' or ',' or '\uFEFF')
            {
                _position++;
            }
            else if (current == '#')
            {
                var length = _text.AsSpan(_position).IndexOfAny('\r', '\n');
                _position = length < 0 ? _text.Length : _position + length;
            }
            else
            {
                return;
            }
        }
    }

    private void ReadNumber()
    {
        _kind = Token.Int;
        if (_text[_position] == '-')
        {
            _position++;
        }

        if (Peek == '0')
        {
            _position++;
            if (char.IsAsciiDigit(Peek))
            {
                throw Error("A number cannot start with zeros.");
            }
        }
        else
        {
            Digits();
        }

        if (Peek == '.')
        {
            _kind = Token.Float;
            _position++;
            Digits();
        }

        if (Peek is 'e' or 'E')
        {
            _kind = Token.Float;
            _position++;
            if (Peek is '+' or '-')
            {
                _position++;
            }

            Digits();
        }

        if (Peek == '.' || IsNameStart(Peek))
        {
            throw Error("A number must be separated from the next name.");
        }
    }

    private readonly char Peek => _position < _text.Length ? _text[_position] : '\0';

    private void Digits()
    {
        if (!char.IsAsciiDigit(Peek))
        {
            throw Error("A number needs a digit here.");
        }

        while (char.IsAsciiDigit(Peek))
        {
            _position++;
        }
    }

    private string ReadString()
    {
        var content = ++_position;
        StringBuilder? builder = null;
        while (true)
        {
            var current = Peek;
            if (_position == _text.Length || current is '\r' or '\n')
            {
                throw Error("The string has no closing quote.");
            }

            _position++;
            if (current == '"')
            {
                break;
            }

            if (current != '\\')
            {
                builder?.Append(current);
                continue;
            }

            builder ??= new StringBuilder().Append(_text, content, _position - 1 - content);
            var escape = Peek;
            _position++;
            switch (escape)
            {
                case '"' or '\\' or '/': builder.Append(escape); break;
                case 'b': builder.Append('\b'); break;
                case 'f': builder.Append('\f'); break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case 'u': ReadUnicodeEscape(builder); break;
                default: throw Error("The string has an unknown escape sequence.");
            }
        }

        var value = builder?.ToString() ?? _text[content..(_position - 1)];
        for (var index = 0; index < value.Length; index++)
        {
            if (char.IsHighSurrogate(value[index]) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
            {
                index++;
            }
            else if (char.IsSurrogate(value[index]))
            {
                throw Error("The string has an incomplete Unicode character.");
            }
        }

        return value;
    }

    // \uXXXX or \u{X...}.
    private void ReadUnicodeEscape(StringBuilder builder)
    {
        var isVariable = Peek == '{';
        var start = isVariable ? _position + 1 : _position;
        var length = isVariable ? _text.AsSpan(start).IndexOf('}') : 4;
        if (length is < 1 or > 8 || start + length > _text.Length
            || !uint.TryParse(_text.AsSpan(start, length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code)
            || (isVariable && !Rune.IsValid(code)))
        {
            throw Error("The string has an invalid Unicode escape.");
        }

        _position = start + length + (isVariable ? 1 : 0);
        if (isVariable)
        {
            builder.Append(new Rune(code).ToString());
        }
        else
        {
            builder.Append((char)code);
        }
    }

    private string ReadBlockString()
    {
        _position += 3;
        var builder = new StringBuilder();
        while (true)
        {
            var rest = _text.AsSpan(_position);
            if (rest.IsEmpty)
            {
                throw Error("The string has no closing quotes.");
            }

            if (rest.StartsWith("\"\"\""))
            {
                _position += 3;
                break;
            }

            if (rest.StartsWith("\\\"\"\""))
            {
                builder.Append("\"\"\"");
                _position += 4;
                continue;
            }

            builder.Append(rest[0]);
            _position++;
        }

        // The common indentation of every line but the first, and blank lines around the text, are not part of it.
        var lines = builder.ToString().ReplaceLineEndings("\n").Split('\n');
        var indentation = int.MaxValue;
        for (var index = 1; index < lines.Length; index++)
        {
            var spaces = lines[index].AsSpan().IndexOfAnyExcept(' ', '\t');
            if (spaces >= 0)
            {
                indentation = Math.Min(indentation, spaces);
            }
        }

        for (var index = 1; index < lines.Length && indentation != int.MaxValue; index++)
        {
            lines[index] = lines[index].Length >= indentation ? lines[index][indentation..] : "";
        }

        static bool IsBlank(string line) => line.AsSpan().IndexOfAnyExcept(' ', '\t') < 0;
        var first = Array.FindIndex(lines, static line => !IsBlank(line));
        return first < 0 ? "" : string.Join('\n', lines[first..(Array.FindLastIndex(lines, static line => !IsBlank(line)) + 1)]);
    }

    private static bool IsNameStart(char value) => char.IsAsciiLetter(value) || value == '_';
}
