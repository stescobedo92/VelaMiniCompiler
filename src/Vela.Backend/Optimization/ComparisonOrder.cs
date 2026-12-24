using System.Globalization;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend.Optimization;

/// <summary>A value of an element that decides its place when all the ones before it are equal.</summary>
/// <param name="Read">How the function reads it from one of its arguments.</param>
/// <param name="IsDescending">Whether the elements with a larger value come first.</param>
/// <param name="IsSubtracted">Whether the function subtracts two of these values, which can fail.</param>
internal sealed record OrderKey(ExpressionSyntax Read, bool IsDescending, bool IsSubtracted);

/// <summary>
/// Finds the order that a function such as <c>if a.total != b.total { return a.total - b.total; } return a.id - b.id;</c>
/// gives to the elements that it compares.
/// </summary>
/// <remarks>
/// It runs the function for every combination of a smaller, an equal and a larger value of each member that the function
/// reads, so it does not matter how the function is written. Anything else that the function does ends the search.
/// </remarks>
internal sealed class ComparisonOrder
{
    private const int MaximumKeys = 3;

    private readonly string _first;
    private readonly string _second;
    private readonly List<string> _paths = [];
    private readonly List<ExpressionSyntax> _reads = [];
    private readonly Dictionary<string, Known> _variables = new(StringComparer.Ordinal);
    private int[] _signs = [];
    private int _subtracted;

    private ComparisonOrder(string first, string second)
    {
        _first = first;
        _second = second;
    }

    /// <summary>Returns the values that decide the order, the most important one first, or null if something else decides it.</summary>
    internal static IReadOnlyList<OrderKey>? Of(BlockSyntax body, string first, string second) =>
        first == second ? null : new ComparisonOrder(first, second).Find(body);

    private List<OrderKey>? Find(BlockSyntax body)
    {
        var combinations = 1;
        var results = new List<(int[] Signs, int Result)>();
        for (var combination = 0; combination < combinations; combination++)
        {
            _variables.Clear();
            _signs = SignsOf(combination);
            if (Run(body, isFunction: true) is not Known.Number { Sign: var result })
            {
                return null;
            }

            // The members that the function reads appear while it runs, and each one has three possible answers.
            results.Add((_signs, result));
            combinations = Power(_paths.Count);
        }

        return Order(results);
    }

    private static int Power(int count) => count switch { 0 => 1, 1 => 3, 2 => 9, _ => 27 };

    private static int[] SignsOf(int combination) => [(combination + 1) % 3 - 1, (combination / 3 + 1) % 3 - 1, (combination / 9 + 1) % 3 - 1];

    /// <summary>Finds the values that decide, one after another, and rejects any answer that they do not explain.</summary>
    private List<OrderKey>? Order(List<(int[] Signs, int Result)> results)
    {
        var order = new List<OrderKey>();
        var used = 0;
        while (results.Exists(static item => item.Result != 0))
        {
            var found = -1;
            for (var key = 0; key < _paths.Count && found < 0; key++)
            {
                foreach (var direction in (int[])[1, -1])
                {
                    if ((used & (1 << key)) == 0 && results.TrueForAll(item => item.Signs[key] == 0 || item.Result == item.Signs[key] * direction))
                    {
                        found = key;
                        order.Add(new OrderKey(_reads[key], direction < 0, (_subtracted & (1 << key)) != 0));
                        break;
                    }
                }
            }

            if (found < 0)
            {
                return null;
            }

            used |= 1 << found;
            results = results.FindAll(item => item.Signs[found] == 0);
        }

        // A subtraction can fail although its result does not matter.
        return order.Count == 0 || (_subtracted & ~used) != 0 ? null : order;
    }

    /// <summary>Runs statements and returns the value of the first return, or null if nothing returns or the function does something else.</summary>
    private Known? Run(BlockSyntax block, bool isFunction)
    {
        foreach (var (index, statement) in block.Statements.Index())
        {
            var result = statement switch
            {
                LetStatementSyntax let => Declare(let.Identifier.Text, let.Type, let.Initializer),
                VarStatementSyntax variable => Declare(variable.Identifier.Text, variable.Type, variable.Initializer),
                ReturnStatementSyntax { Expression: { } value } => Evaluate(value) ?? Known.Unknown,
                IfStatementSyntax conditional => Run(conditional),
                ExpressionStatementSyntax { Expression: not AssignmentExpressionSyntax } last when isFunction && index == block.Statements.Count - 1 => Evaluate(last.Expression) ?? Known.Unknown,
                _ => Known.Unknown
            };
            if (result is not null)
            {
                return result;
            }
        }

        return null;
    }

    private Known? Run(IfStatementSyntax conditional) => Evaluate(conditional.Condition) switch
    {
        Known.Truth { Value: true } => Run(conditional.ThenBlock, isFunction: false),
        Known.Truth when conditional.ElseClause is { } otherwise => otherwise.ElseIf is { } next ? Run(next) : Run(otherwise.Block, isFunction: false),
        Known.Truth => null,
        _ => Known.Unknown
    };

    private Known? Declare(string name, TypeSyntax? type, ExpressionSyntax value)
    {
        if (type is not null || name == _first || name == _second || Evaluate(value) is not { } known || !_variables.TryAdd(name, known))
        {
            return Known.Unknown;
        }

        return null;
    }

    private Known? Evaluate(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax group:
                return Evaluate(group.Expression);
            case LiteralExpressionSyntax { LiteralToken.Kind: TokenKind.TrueKeyword or TokenKind.FalseKeyword } literal:
                return new Known.Truth(literal.LiteralToken.Kind == TokenKind.TrueKeyword);
            case LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral } token } when int.TryParse(token.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var number):
                return new Known.Number(Math.Sign(number), IsZero: number == 0);
            case NameExpressionSyntax name when _variables.TryGetValue(name.Identifier.Text, out var known):
                return known;
            case NameExpressionSyntax or MemberAccessExpressionSyntax:
                return ReadMember(expression);
            case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } negation:
                return Evaluate(negation.Operand) is Known.Number operand ? operand with { Sign = -operand.Sign } : null;
            case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Bang } denial:
                return Evaluate(denial.Operand) is Known.Truth truth ? new Known.Truth(!truth.Value) : null;
            case CallExpressionSyntax { Callee: NameExpressionSyntax { Identifier.Text: "Int" }, Arguments: [{ IsNamed: false } argument], TypeArguments.Count: 0 }:
                // The conversion of a difference between two Long fails when it does not fit, as the subtraction of two Int does.
                return Evaluate(argument.Expression) as Known.Number;
            case IfExpressionSyntax conditional:
                return Evaluate(conditional.Condition) is Known.Truth condition ? Evaluate(condition.Value ? conditional.WhenTrue : conditional.WhenFalse) : null;
            case BinaryExpressionSyntax binary:
                return Evaluate(binary);
            default:
                return null;
        }
    }

    private Known? Evaluate(BinaryExpressionSyntax binary)
    {
        if (Evaluate(binary.Left) is not { } left)
        {
            return null;
        }

        if (binary.OperatorToken.Kind is TokenKind.AmpersandAmpersand or TokenKind.PipePipe)
        {
            return left is not Known.Truth condition ? null
                : condition.Value == (binary.OperatorToken.Kind == TokenKind.PipePipe) ? left
                : Evaluate(binary.Right) as Known.Truth;
        }

        switch (left, Evaluate(binary.Right))
        {
            case (Known.Member one, Known.Member other) when one.Key == other.Key && one.IsFirst != other.IsFirst:
                var sign = one.IsFirst ? _signs[one.Key] : -_signs[one.Key];
                if (binary.OperatorToken.Kind != TokenKind.Minus)
                {
                    return Compare(binary.OperatorToken.Kind, sign);
                }

                _subtracted |= 1 << one.Key;
                return new Known.Number(sign, IsZero: false);

            // Only its sign is known, so it can only be compared with zero.
            case (Known.Number { IsZero: false } value, Known.Number { IsZero: true }):
                return Compare(binary.OperatorToken.Kind, value.Sign);
            case (Known.Number { IsZero: true }, Known.Number { IsZero: false } value):
                return Compare(binary.OperatorToken.Kind, -value.Sign);
            default:
                return null;
        }
    }

    private static Known.Truth? Compare(TokenKind operation, int sign) => operation switch
    {
        TokenKind.Less => new Known.Truth(sign < 0),
        TokenKind.LessOrEqual => new Known.Truth(sign <= 0),
        TokenKind.Greater => new Known.Truth(sign > 0),
        TokenKind.GreaterOrEqual => new Known.Truth(sign >= 0),
        TokenKind.EqualsEquals => new Known.Truth(sign == 0),
        TokenKind.BangEquals => new Known.Truth(sign != 0),
        _ => null
    };

    /// <summary>Returns an argument of the function, or a member of it, or a member of that member.</summary>
    private Known.Member? ReadMember(ExpressionSyntax expression)
    {
        var path = string.Empty;
        var root = expression;
        while (root is MemberAccessExpressionSyntax member)
        {
            path = "." + member.Member.Text + path;
            root = member.Receiver;
        }

        if (root is not NameExpressionSyntax { Identifier.Text: var name } || (name != _first && name != _second))
        {
            return null;
        }

        var key = _paths.IndexOf(path);
        if (key < 0)
        {
            if (_paths.Count == MaximumKeys)
            {
                return null;
            }

            key = _paths.Count;
            _paths.Add(path);
            _reads.Add(expression);
        }

        return new Known.Member(key, name == _first);
    }

    /// <summary>What is known about a value in one of the combinations.</summary>
    private abstract record Known
    {
        public static Known Unknown { get; } = new Nothing();

        /// <summary>A value that the function reads from one of its arguments.</summary>
        public sealed record Member(int Key, bool IsFirst) : Known;

        public sealed record Number(int Sign, bool IsZero) : Known;

        public sealed record Truth(bool Value) : Known;

        private sealed record Nothing : Known;
    }
}
