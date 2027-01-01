using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend.Optimization;

/// <summary>
/// Finds the lists, arrays and text builders that only the variable that has them can reach. The program never sees whether
/// they are objects of their own, so generated code can keep them in another way:
/// <list type="bullet">
/// <item>The lists inside a list of lists do not need an object each: the outer list has their count and their elements.</item>
/// <item>A list or an array that each iteration of a loop creates again can be the one of the iteration before, empty.</item>
/// <item>A text builder can be one that the thread has already used, empty.</item>
/// </list>
/// </summary>
/// <remarks>
/// A use that is not understood gives the collection to somebody else. So does a function value, which can run later.
/// </remarks>
internal sealed class OwnedCollections
{
    private readonly List<Dictionary<string, Variable?>> _scopes = [[]];
    private readonly List<Variable> _variables = [];
    private readonly Func<CallExpressionSyntax, string?> _operation;
    private int _loops;
    private int _functions;

    private OwnedCollections(Func<CallExpressionSyntax, string?> operation) => _operation = operation;

    /// <summary>Gets the positions of the names of the variables whose list keeps its inner lists itself.</summary>
    internal IReadOnlySet<int> Tables { get; private set; } = new HashSet<int>();

    /// <summary>Gets the positions of the names of the variables that name an inner list of a table.</summary>
    internal IReadOnlySet<int> Rows { get; private set; } = new HashSet<int>();

    /// <summary>Gets the positions of the names of the variables of a loop whose collection can serve for all its iterations.</summary>
    internal IReadOnlySet<int> Reused { get; private set; } = new HashSet<int>();

    /// <summary>Gets the positions where the program uses each text builder, in order, by the position of the name of its variable.</summary>
    internal IReadOnlyDictionary<int, int[]> Builders { get; private set; } = new Dictionary<int, int[]>();

    internal static OwnedCollections None { get; } = new(static _ => null);

    /// <summary>Returns what is known about the variables of a function, which is not asynchronous.</summary>
    /// <param name="statements">The statements of the function.</param>
    /// <param name="operation">Gives the name of the operation of the text module that an expression calls, or null.</param>
    internal static OwnedCollections Of(IReadOnlyList<StatementSyntax> statements, Func<CallExpressionSyntax, string?> operation)
    {
        var found = new OwnedCollections(operation);
        foreach (var statement in statements)
        {
            found.Visit(statement);
        }

        found.Tables = found.Positions(static variable => variable.IsTable);
        found.Rows = found.Positions(static variable => variable.Table is { IsTable: true });
        found.Reused = found.Positions(static variable => variable is { Table: null, IsShared: false, Loops: > 0, Function: 0, Uses: null });
        found.Builders = found._variables.Where(static variable => variable is { IsShared: false, Uses: not null })
            .ToDictionary(static variable => variable.Position, static variable => variable.Uses!.Order().ToArray());
        return found;
    }

    private HashSet<int> Positions(Func<Variable, bool> isIncluded) => [.. _variables.Where(isIncluded).Select(static variable => variable.Position)];

    private Variable? Find(ExpressionSyntax expression)
    {
        if (Inner(expression) is NameExpressionSyntax { Identifier.Text: var name })
        {
            for (var index = _scopes.Count - 1; index >= 0; index--)
            {
                if (_scopes[index].TryGetValue(name, out var variable))
                {
                    if (variable is not null && variable.Function != _functions)
                    {
                        variable.Share();
                    }

                    _ = variable?.Uses?.Add(Inner(expression).Span.Start);
                    return variable;
                }
            }
        }

        return null;
    }

    /// <summary>Returns the table of an inner list, which is an element of the table or a variable that names one.</summary>
    private Variable? FindRow(ExpressionSyntax expression, out ExpressionSyntax? index)
    {
        index = null;
        if (Inner(expression) is IndexExpressionSyntax element && Find(element.Receiver) is { MayBeTable: true } table)
        {
            index = element.Index;
            return table;
        }

        return Find(expression)?.Table;
    }

    private void Declare(string name, Variable? variable)
    {
        _scopes[^1][name] = variable;
        if (variable is not null)
        {
            _variables.Add(variable);
        }
    }

    private void EndScope()
    {
        foreach (var variable in _scopes[^1].Values)
        {
            if (variable?.Table is { } table)
            {
                table.Open--;
            }
        }

        _scopes.RemoveAt(_scopes.Count - 1);
    }

    private void Visit(SyntaxNode? node)
    {
        switch (node)
        {
            case null or TypeSyntax:
                break;
            case BlockSyntax block:
                _scopes.Add([]);
                VisitChildren(block);
                EndScope();
                break;
            case LetStatementSyntax let:
                VisitBinding(let.Identifier.Text, let.Identifier.Span.Start, let.Initializer);
                break;
            case VarStatementSyntax variable:
                VisitBinding(variable.Identifier.Text, variable.Identifier.Span.Start, variable.Initializer);
                break;
            case ConstStatementSyntax constant:
                Visit(constant.Initializer);
                Declare(constant.Identifier.Text, null);
                break;
            case TupleDestructuringStatementSyntax tuple:
                Visit(tuple.Initializer);
                Hide(tuple.Bindings.Select(static name => name.Text));
                break;
            case RecordDestructuringStatementSyntax record:
                Visit(record.Initializer);
                Hide(record.Fields.Select(static name => name.Text));
                break;
            case ForStatementSyntax loop:
                VisitLoop(loop);
                break;
            case WhileStatementSyntax loop:
                _loops++;
                VisitChildren(loop);
                _loops--;
                break;
            case CatchClauseSyntax handler:
                VisitScope([handler.Identifier.Text], handler);
                break;
            case MatchCaseSyntax { Pattern: VariantMatchPatternSyntax variant } option:
                VisitScope(variant.Bindings.Select(static name => name.Text), option);
                break;
            case MatchArmSyntax { Pattern: VariantMatchPatternSyntax variant } arm:
                VisitScope(variant.Bindings.Select(static name => name.Text), arm);
                break;
            case LambdaExpressionSyntax lambda:
                _functions++;
                VisitScope(lambda.Parameters.Select(static parameter => parameter.Identifier.Text), lambda);
                _functions--;
                break;
            case DeferStatementSyntax defer:
                _functions++;
                VisitChildren(defer);
                _functions--;
                break;
            case AssignmentExpressionSyntax assignment:
                VisitAssignment(assignment);
                break;
            case NameExpressionSyntax name:
                // Nothing around the name says that it only uses the elements.
                Find(name)?.Share();
                break;
            case MemberAccessExpressionSyntax { Member.Text: "count" or "is_empty" or "length" } member when FindRow(member.Receiver, out var index) is not null:
                Visit(index);
                break;
            case MemberAccessExpressionSyntax { Member.Text: "count" or "is_empty" or "length" } member when Find(member.Receiver) is not null:
                break;
            case IndexExpressionSyntax index when Find(index.Receiver) is { } collection:
                collection.ShareRows();
                Visit(index.Index);
                break;
            case CallExpressionSyntax { Callee: MemberAccessExpressionSyntax member } call:
                VisitMethod(call, member);
                break;
            default:
                VisitChildren(node);
                break;
        }
    }

    private void VisitChildren(SyntaxNode node)
    {
        foreach (var child in OperationTree.Children(node))
        {
            Visit(child);
        }
    }

    private void VisitScope(IEnumerable<string> names, SyntaxNode node)
    {
        _scopes.Add([]);
        Hide(names);
        VisitChildren(node);
        EndScope();
    }

    /// <summary>Declares variables that hide the ones with the same name.</summary>
    private void Hide(IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            Declare(name, null);
        }
    }

    private void VisitBinding(string name, int position, ExpressionSyntax initializer)
    {
        if (Construction(initializer) is { } construction)
        {
            VisitChildren(construction);
            Declare(name, new Variable(position, _loops, _functions, null) { MayBeTable = construction.TypeArguments is [NamedTypeSyntax { Identifier.Text: "List" or "Vector", QuestionToken: null }] });
        }
        else if (Inner(initializer) is CallExpressionSyntax call && _operation(call) == "builder")
        {
            Declare(name, new Variable(position, _loops, _functions, null) { Uses = [] });
        }
        else if (Inner(initializer) is IndexExpressionSyntax && FindRow(initializer, out var index) is { } table)
        {
            Visit(index);
            table.Open++;
            Declare(name, new Variable(position, _loops, _functions, table));
        }
        else
        {
            Visit(initializer);
            Declare(name, null);
        }
    }

    private void VisitLoop(ForStatementSyntax loop)
    {
        var collection = Find(loop.Collection);
        var row = FindRow(loop.Collection, out var index);
        if (row is null && collection is null)
        {
            Visit(loop.Collection);
        }

        Visit(index);

        // The place of the inner list cannot change while the loop reads it.
        var open = row ?? (collection is { MayBeTable: true } ? collection : null);
        if (open is not null)
        {
            open.Open++;
        }

        _loops++;
        _scopes.Add([]);
        if (loop.DestructuringBindings is { } names)
        {
            Hide(names.Select(static name => name.Text));
        }
        else if (row is null && open is not null)
        {
            open.Open++;
            Declare(loop.Identifier.Text, new Variable(loop.Identifier.Span.Start, _loops, _functions, open));
        }
        else
        {
            Declare(loop.Identifier.Text, null);
        }

        Visit(loop.Body);
        EndScope();
        _loops--;
        if (open is not null)
        {
            open.Open--;
        }
    }

    private void VisitAssignment(AssignmentExpressionSyntax assignment)
    {
        if (Inner(assignment.Target) is IndexExpressionSyntax target && Find(target.Receiver) is { } collection)
        {
            collection.ShareRows();
            Visit(target.Index);
        }
        else
        {
            Visit(assignment.Target);
        }

        Visit(assignment.Value);
    }

    private void VisitMethod(CallExpressionSyntax call, MemberAccessExpressionSyntax member)
    {
        var name = member.Member.Text;
        if (FindRow(member.Receiver, out var index) is { } table)
        {
            if (name is not ("append" or "clear" or "pop" or "copy"))
            {
                table.ShareRows();
            }

            Visit(index);
            table.Open++;
            VisitArguments(call);
            table.Open--;
            return;
        }

        if (Find(member.Receiver) is not { } collection)
        {
            VisitChildren(call);
            return;
        }

        if (collection.Uses is null ? !KeepsItsCollection(name) : !OnlyAddsText(name))
        {
            collection.Share();
        }

        if (collection.MayBeTable && !(name == "reserve" || (name == "append" && call.Arguments is [var only] && IsNew(only.Expression))))
        {
            collection.ShareRows();
        }

        if (collection.Open > 0)
        {
            // The table can move its lists while something else uses one of them.
            collection.ShareRows();
        }

        VisitArguments(call);
    }

    private void VisitArguments(CallExpressionSyntax call)
    {
        foreach (var argument in call.Arguments)
        {
            Visit(argument);
        }
    }

    /// <summary>Whether a method of a list or an array gives its elements, or a new collection, and never the collection itself.</summary>
    private static bool KeepsItsCollection(string method) => method is "append" or "append_all" or "pop" or "clear" or "reserve" or "insert" or "remove_at"
        or "copy" or "sort" or "sort_by" or "sort_with" or "binary_search" or "sum" or "map" or "filter" or "any" or "all" or "slice" or "first" or "last"
        or "reverse" or "contains" or "index_of" or "fill";

    /// <summary>
    /// Whether a method of a text builder adds to it or gives its text. A program that empties a text builder uses it again
    /// itself, and the characters that it had before would stay in its memory.
    /// </summary>
    private static bool OnlyAddsText(string method) => method is "append" or "append_int" or "append_char" or "append_line" or "to_text";

    /// <summary>Whether an expression creates a list, which nothing else has yet.</summary>
    private static bool IsNew(ExpressionSyntax expression) => Construction(expression) is not null || Inner(expression) is ListExpressionSyntax;

    private static CallExpressionSyntax? Construction(ExpressionSyntax expression) =>
        Inner(expression) is CallExpressionSyntax { Callee: NameExpressionSyntax { Identifier.Text: "List" or "Vector" or "Array" } } call ? call : null;

    private static ExpressionSyntax Inner(ExpressionSyntax expression) => expression is ParenthesizedExpressionSyntax group ? Inner(group.Expression) : expression;

    /// <param name="position">The position of the name in the declaration.</param>
    /// <param name="loops">The loops around the declaration.</param>
    /// <param name="function">The function values around the declaration.</param>
    /// <param name="table">The table that has the list, when the variable names an inner list.</param>
    private sealed class Variable(int position, int loops, int function, Variable? table)
    {
        private bool _hasSharedRows;

        public int Position { get; } = position;

        public int Loops { get; } = loops;

        public int Function { get; } = function;

        public Variable? Table { get; } = table;

        /// <summary>Gets whether something else can have the collection.</summary>
        public bool IsShared { get; private set; }

        /// <summary>Gets whether the variable has a list of lists.</summary>
        public bool MayBeTable { get; init; }

        /// <summary>Gets the positions where the program uses a text builder, or null when the variable has another collection.</summary>
        public HashSet<int>? Uses { get; init; }

        /// <summary>Gets or sets how many uses of an inner list are not over.</summary>
        public int Open { get; set; }

        public bool IsTable => MayBeTable && !IsShared && !_hasSharedRows;

        public void Share()
        {
            IsShared = true;
            Table?.ShareRows();
        }

        /// <summary>Notes that something else can have an inner list, or that the program uses it in another way.</summary>
        public void ShareRows()
        {
            _hasSharedRows = true;
            Table?.ShareRows();
        }
    }
}
