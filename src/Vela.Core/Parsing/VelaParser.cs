using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Core.Parsing;

/// <summary>Builds a syntax tree from Vela tokens while recovering from independent errors.</summary>
public sealed class VelaParser
{
    private readonly SourceText _source;
    private readonly IReadOnlyList<SyntaxToken> _tokens;
    private readonly SyntaxTrivia[] _documentation;
    private readonly LexResult _lexResult;
    private readonly DiagnosticBag _diagnostics = new();
    private readonly HashSet<int> _usedDocumentation = [];
    private int _position;

    // The second half of a token split by MatchGenericClose, consumed before the next lexer token.
    private SyntaxToken? _splitRemainder;

    public VelaParser(SourceText source)
        : this(source, new VelaLexer(source ?? throw new ArgumentNullException(nameof(source))).Lex())
    {
    }

    private VelaParser(SourceText source, LexResult lexResult)
    {
        _source = source;
        _lexResult = lexResult;
        _tokens = lexResult.Tokens;
        // The lexer records trivia in source order, so this array is sorted by span and can be binary searched.
        _documentation = lexResult.Trivia.Where(static trivia => trivia.IsDocumentation).ToArray();
        _diagnostics.AddRange(lexResult.Diagnostics);
    }

    public static ParseResult Parse(SourceText source) => new VelaParser(source).ParseCompilationUnit();

    /// <summary>Parses an isolated file using absolute offsets in a combined source buffer.</summary>
    public static ParseResult ParseDocument(SourceText combined, SourceText document, int start)
    {
        ArgumentNullException.ThrowIfNull(combined);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        if (!combined.Text.AsSpan(start, document.Length).SequenceEqual(document.Text))
        {
            throw new ArgumentException("The source segment does not match the document.", nameof(document));
        }

        return new VelaParser(combined, new VelaLexer(combined, start, document.Length).Lex()).ParseCompilationUnit();
    }

    public ParseResult ParseCompilationUnit()
    {
        var members = new List<StatementSyntax>();

        while (Current.Kind != TokenKind.EndOfFile)
        {
            SkipNewLines();
            if (Current.Kind == TokenKind.EndOfFile)
            {
                break;
            }

            var documentation = FindDocumentation(Current.Span.Start);
            members.Add(ParseStatement(documentation));
        }

        var endOfFile = Match(TokenKind.EndOfFile);
        ReportOrphanDocumentation();
        return new ParseResult(new CompilationUnitSyntax(members, endOfFile), _diagnostics.Items.ToArray(), _lexResult);
    }

    private List<AttributeSyntax> ParseAttributes()
    {
        var attributes = new List<AttributeSyntax>();
        while (Current.Kind == TokenKind.At)
        {
            var at = NextToken();
            var name = Match(TokenKind.Identifier);
            SyntaxToken? left = null;
            SyntaxToken? right = null;
            var arguments = new List<ExpressionSyntax>();
            if (Current.Kind == TokenKind.LeftParen)
            {
                left = NextToken();
                SkipNewLines();
                if (Current.Kind != TokenKind.RightParen)
                {
                    do
                    {
                        arguments.Add(ParseExpression());
                        if (Current.Kind != TokenKind.Comma)
                        {
                            break;
                        }

                        _ = NextToken();
                        SkipNewLines();
                    }
                    while (Current.Kind is not TokenKind.RightParen and not TokenKind.EndOfFile);
                }

                SkipNewLines();
                right = Match(TokenKind.RightParen);
            }

            attributes.Add(new AttributeSyntax(at, name, left, arguments, right));
            SkipNewLines();
        }

        return attributes;
    }

    private StatementSyntax ParseStatement(
        DocumentationCommentSyntax? documentation = null,
        IReadOnlyList<AttributeSyntax>? attributes = null)
    {
        attributes ??= Current.Kind == TokenKind.At ? ParseAttributes() : [];
        var statement = Current.Kind switch
        {
            TokenKind.IncludeKeyword => ParseIncludeDirective(),
            TokenKind.Identifier when Current.Text == "module" && PeekToken(1).Kind == TokenKind.Identifier => ParseIncludeDirective(),
            TokenKind.Identifier when Current.Text is "private" or "internal" &&
                PeekToken(1).Kind is TokenKind.FfiKeyword or TokenKind.AsyncKeyword or TokenKind.FnKeyword or
                    TokenKind.ClassKeyword or TokenKind.StructKeyword or TokenKind.InterfaceKeyword or
                    TokenKind.EnumKeyword or TokenKind.RecordKeyword or TokenKind.ConstKeyword => ParseVisibleDeclaration(documentation, attributes),
            TokenKind.PublicKeyword => ParseVisibleDeclaration(documentation, attributes),
            TokenKind.LetKeyword => ParseLetStatement(),
            TokenKind.VarKeyword => ParseVarStatement(),
            TokenKind.ConstKeyword => ParseConstStatement(documentation),
            TokenKind.AsyncKeyword => ParseAsyncFunctionDeclaration(documentation: documentation, attributes: attributes),
            TokenKind.FnKeyword => ParseFunctionDeclaration(documentation: documentation, attributes: attributes),
            TokenKind.RecordKeyword => ParseRecordDeclaration(documentation, attributes),
            TokenKind.EnumKeyword => ParseEnumDeclaration(null, documentation, attributes),
            TokenKind.ClassKeyword or TokenKind.StructKeyword or TokenKind.InterfaceKeyword => ParseObjectDeclaration(null, documentation, attributes),
            TokenKind.ReturnKeyword => ParseReturnStatement(),
            TokenKind.AssertKeyword => ParseAssertStatement(),
            TokenKind.DeferKeyword => ParseDeferStatement(),
            TokenKind.TryKeyword => ParseTryStatement(),
            TokenKind.IfKeyword => ParseIfStatement(),
            TokenKind.ForKeyword => ParseForStatement(),
            TokenKind.WhileKeyword => ParseWhileStatement(),
            TokenKind.BreakKeyword => ParseBreakStatement(),
            TokenKind.ContinueKeyword => ParseContinueStatement(),
            TokenKind.SwitchKeyword => ParseSwitchStatement(),
            TokenKind.MatchKeyword => ParseMatchStatement(),
            _ => ParseExpressionStatement()
        };

        if (attributes.Count > 0 && statement is not FunctionDeclarationSyntax and not RecordDeclarationSyntax and not ObjectDeclarationSyntax and not EnumDeclarationSyntax)
        {
            _diagnostics.ReportError("P012", attributes[0].Span, "Attributes can only target declarations or object members.", "Move the attribute directly before a function, type, field, or method declaration.");
        }

        return statement;
    }

    private StatementSyntax ParseVisibleDeclaration(DocumentationCommentSyntax? documentation, IReadOnlyList<AttributeSyntax> attributes)
    {
        var modifier = NextToken();
        var declaration = ParseModifiedDeclaration(modifier, documentation, attributes);
        return declaration with { Visibility = modifier };
    }

    private StatementSyntax ParseModifiedDeclaration(SyntaxToken modifier, DocumentationCommentSyntax? documentation, IReadOnlyList<AttributeSyntax> attributes)
    {
        var publicKeyword = modifier.Kind == TokenKind.PublicKeyword ? modifier : null;
        if (Current.Kind == TokenKind.RecordKeyword)
        {
            return ParseRecordDeclaration(documentation, attributes);
        }

        if (Current.Kind == TokenKind.ConstKeyword)
        {
            return ParseConstStatement(documentation);
        }

        if (Current.Kind is TokenKind.FfiKeyword or TokenKind.AsyncKeyword or TokenKind.FnKeyword)
        {
            var ffiKeyword = Current.Kind == TokenKind.FfiKeyword ? NextToken() : null;
            var asyncKeyword = Current.Kind == TokenKind.AsyncKeyword ? NextToken() : null;
            return ParseFunctionDeclaration(publicKeyword, ffiKeyword, asyncKeyword, documentation, attributes);
        }

        if (Current.Kind is TokenKind.ClassKeyword or TokenKind.StructKeyword or TokenKind.InterfaceKeyword)
        {
            return ParseObjectDeclaration(publicKeyword, documentation, attributes);
        }

        if (Current.Kind == TokenKind.EnumKeyword)
        {
            return ParseEnumDeclaration(publicKeyword, documentation, attributes);
        }

        _diagnostics.ReportError(
            "P007",
            Current.Span,
            $"The '{modifier.Text}' modifier must declare a function, constant, class, struct, interface, record or enum.",
            "Use 'public fn', 'public async fn', 'public ffi fn', 'public class', 'public struct', 'public interface', or 'public enum'.");
        SynchronizeToStatementBoundary();
        return new ExpressionStatementSyntax(new LiteralExpressionSyntax(SyntaxToken.Missing(TokenKind.Identifier, modifier.Span.End)));
    }

    private IncludeDirectiveSyntax ParseIncludeDirective()
    {
        var include = NextToken();
        var segments = new List<SyntaxToken> { Match(TokenKind.Identifier) };
        var dots = new List<SyntaxToken>();
        while (Current.Kind == TokenKind.Dot)
        {
            dots.Add(NextToken());
            segments.Add(Match(TokenKind.Identifier));
        }

        SyntaxToken? asKeyword = null;
        SyntaxToken? alias = null;
        if (Current.Kind == TokenKind.AsKeyword)
        {
            asKeyword = NextToken();
            alias = Match(TokenKind.Identifier);
        }

        ConsumeStatementTerminator();
        return new IncludeDirectiveSyntax(include, segments, dots, asKeyword, alias);
    }

    private StatementSyntax ParseLetStatement()
    {
        var keyword = Match(TokenKind.LetKeyword);
        if (Current.Kind == TokenKind.LeftParen)
        {
            var left = NextToken();
            var bindings = ParseDestructuringNames(TokenKind.RightParen);
            var right = Match(TokenKind.RightParen);
            var tupleEquals = Match(TokenKind.Equals);
            var tupleInitializer = ParseExpression();
            ConsumeStatementTerminator();
            return new TupleDestructuringStatementSyntax(keyword, left, bindings, right, tupleEquals, tupleInitializer);
        }

        if (Current.Kind == TokenKind.Identifier && PeekToken(1).Kind == TokenKind.LeftBrace)
        {
            var recordType = NextToken();
            var left = NextToken();
            var fields = ParseDestructuringNames(TokenKind.RightBrace);
            var right = Match(TokenKind.RightBrace);
            var recordEquals = Match(TokenKind.Equals);
            var recordInitializer = ParseExpression();
            ConsumeStatementTerminator();
            return new RecordDestructuringStatementSyntax(keyword, recordType, left, fields, right, recordEquals, recordInitializer);
        }

        var identifier = Match(TokenKind.Identifier);
        var (colon, type) = ParseOptionalTypeAnnotation();
        var equals = Match(TokenKind.Equals);
        var initializer = ParseExpression();
        ConsumeStatementTerminator();
        return new LetStatementSyntax(keyword, identifier, colon, type, equals, initializer);
    }

    private List<SyntaxToken> ParseDestructuringNames(TokenKind closingKind)
    {
        var names = new List<SyntaxToken>();
        var uniqueNames = new HashSet<string>(StringComparer.Ordinal);
        if (Current.Kind == closingKind)
        {
            _diagnostics.ReportError("P016", Current.Span, "A destructuring pattern cannot be empty.", "Bind at least one name or use a normal let declaration.");
            return names;
        }

        do
        {
            var name = Match(TokenKind.Identifier);
            if (name.Text != "_" && !uniqueNames.Add(name.Text))
            {
                _diagnostics.ReportError("P016", name.Span, $"Duplicate destructuring binding '{name.Text}'.", "Use each binding name once or use '_' to discard a value.");
            }

            names.Add(name);
            if (Current.Kind != TokenKind.Comma)
            {
                break;
            }

            _ = NextToken();
        }
        while (Current.Kind != closingKind && Current.Kind != TokenKind.EndOfFile);

        return names;
    }

    private ConstStatementSyntax ParseConstStatement(DocumentationCommentSyntax? documentation)
    {
        var keyword = Match(TokenKind.ConstKeyword);
        var identifier = Match(TokenKind.Identifier);
        var (colon, type) = ParseOptionalTypeAnnotation();
        var equals = Match(TokenKind.Equals);
        var initializer = ParseExpression();
        ConsumeStatementTerminator();
        UseDocumentation(documentation);
        return new ConstStatementSyntax(keyword, identifier, colon, type, equals, initializer, documentation);
    }

    private VarStatementSyntax ParseVarStatement()
    {
        var keyword = Match(TokenKind.VarKeyword);
        var identifier = Match(TokenKind.Identifier);
        var (colon, type) = ParseOptionalTypeAnnotation();
        var equals = Match(TokenKind.Equals);
        var initializer = ParseExpression();
        ConsumeStatementTerminator();
        return new VarStatementSyntax(keyword, identifier, colon, type, equals, initializer);
    }

    private FunctionDeclarationSyntax ParseFunctionDeclaration(
        SyntaxToken? publicKeyword = null,
        SyntaxToken? ffiKeyword = null,
        SyntaxToken? asyncKeyword = null,
        DocumentationCommentSyntax? documentation = null,
        IReadOnlyList<AttributeSyntax>? attributes = null)
    {
        var keyword = Match(TokenKind.FnKeyword);
        var identifier = Match(TokenKind.Identifier);
        var genericParameters = ParseOptionalGenericParameters();
        var leftParenthesis = Match(TokenKind.LeftParen);
        var parameters = ParseParameters();
        var rightParenthesis = Match(TokenKind.RightParen);
        SyntaxToken? arrow = null;
        TypeSyntax? returnType = null;
        if (Current.Kind == TokenKind.Arrow)
        {
            arrow = NextToken();
            returnType = ParseType();
        }

        var body = ParseBlock();
        var function = new FunctionDeclarationSyntax(
            publicKeyword,
            ffiKeyword,
            asyncKeyword,
            keyword,
            identifier,
            genericParameters,
            leftParenthesis,
            parameters,
            rightParenthesis,
            arrow,
            returnType,
            body.LeftBrace,
            body,
            documentation,
            attributes ?? []);
        UseDocumentation(documentation);
        ValidateFunctionDocumentation(function);
        return function;
    }

    private FunctionDeclarationSyntax ParseAsyncFunctionDeclaration(
        SyntaxToken? publicKeyword = null,
        SyntaxToken? ffiKeyword = null,
        DocumentationCommentSyntax? documentation = null,
        IReadOnlyList<AttributeSyntax>? attributes = null)
    {
        var asyncKeyword = Match(TokenKind.AsyncKeyword);
        if (Current.Kind != TokenKind.FnKeyword)
        {
            _diagnostics.ReportError("P011", Current.Span, "The 'async' modifier must precede a function declaration.", "Use syntax such as 'async fn fetch() -> Text { ... }'.");
        }

        return ParseFunctionDeclaration(publicKeyword, ffiKeyword, asyncKeyword, documentation, attributes);
    }

    private ObjectDeclarationSyntax ParseObjectDeclaration(
        SyntaxToken? publicKeyword,
        DocumentationCommentSyntax? documentation,
        IReadOnlyList<AttributeSyntax>? attributes = null)
    {
        var keyword = NextToken();
        var kind = keyword.Kind switch
        {
            TokenKind.ClassKeyword => ObjectDeclarationKind.Class,
            TokenKind.StructKeyword => ObjectDeclarationKind.Struct,
            TokenKind.InterfaceKeyword => ObjectDeclarationKind.Interface,
            _ => throw new InvalidOperationException("Expected an object declaration keyword.")
        };
        var identifier = Match(TokenKind.Identifier);
        var genericParameters = ParseOptionalGenericParameters();
        SyntaxToken? constructorLeftParenthesis = null;
        SyntaxToken? constructorRightParenthesis = null;
        IReadOnlyList<ParameterSyntax> constructorParameters = [];
        if (kind == ObjectDeclarationKind.Class)
        {
            if (Current.Kind != TokenKind.LeftParen)
            {
                _diagnostics.ReportError("P013", Current.Span, $"Class '{identifier.Text}' must declare a primary constructor parameter list.", $"Write 'class {identifier.Text}()' even when the constructor has no parameters.");
                constructorLeftParenthesis = SyntaxToken.Missing(TokenKind.LeftParen, Current.Span.Start);
                constructorRightParenthesis = SyntaxToken.Missing(TokenKind.RightParen, Current.Span.Start);
            }
            else
            {
                constructorLeftParenthesis = NextToken();
                constructorParameters = ParseParameters();
                constructorRightParenthesis = Match(TokenKind.RightParen);
            }
        }
        else if (Current.Kind == TokenKind.LeftParen)
        {
            _diagnostics.ReportError("P013", Current.Span, $"Only classes can declare a primary constructor; '{identifier.Text}' is a {kind.ToString().ToLowerInvariant()}.", "Remove the parameter list and keep struct construction field-based.");
            _ = NextToken();
            _ = ParseParameters();
            _ = Match(TokenKind.RightParen);
        }

        SyntaxToken? implementsKeyword = null;
        var implementedInterfaces = new List<TypeSyntax>();
        if (Current.Kind == TokenKind.ImplementsKeyword)
        {
            implementsKeyword = NextToken();
            do
            {
                implementedInterfaces.Add(ParseType());
                if (Current.Kind != TokenKind.Comma)
                {
                    break;
                }

                NextToken();
            }
            while (Current.Kind is not TokenKind.LeftBrace and not TokenKind.EndOfFile);
        }

        var leftBrace = Match(TokenKind.LeftBrace);
        SkipNewLines();
        var members = new List<ObjectMemberSyntax>();
        while (Current.Kind is not TokenKind.RightBrace and not TokenKind.EndOfFile)
        {
            SkipNewLines();
            if (Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile)
            {
                break;
            }

            var memberDocumentation = FindDocumentation(Current.Span.Start);
            var memberAttributes = Current.Kind == TokenKind.At ? ParseAttributes() : [];
            members.Add(kind == ObjectDeclarationKind.Interface
                ? ParseInterfaceMember(memberDocumentation, memberAttributes)
                : ParseObjectMember(memberDocumentation, memberAttributes));
        }

        var rightBrace = Match(TokenKind.RightBrace);
        var declaration = new ObjectDeclarationSyntax(
            publicKeyword,
            keyword,
            kind,
            identifier,
            genericParameters,
            constructorLeftParenthesis,
            constructorParameters,
            constructorRightParenthesis,
            implementsKeyword,
            implementedInterfaces,
            leftBrace,
            members,
            rightBrace,
            documentation,
            attributes ?? []);
        UseDocumentation(documentation);
        return declaration;
    }

    private SyntaxToken? ParseMemberVisibility() =>
        Current.Kind == TokenKind.PublicKeyword ||
            Current.Kind == TokenKind.Identifier && Current.Text is "private" or "internal" && PeekToken(1).Kind != TokenKind.Colon
            ? NextToken() : null;

    private ObjectMemberSyntax ParseObjectMember(DocumentationCommentSyntax? documentation, IReadOnlyList<AttributeSyntax>? attributes = null)
    {
        var visibility = ParseMemberVisibility();
        if (Current.Kind is TokenKind.FnKeyword or TokenKind.AsyncKeyword)
        {
            var method = Current.Kind == TokenKind.AsyncKeyword
                ? ParseAsyncFunctionDeclaration(documentation: documentation, attributes: attributes)
                : ParseFunctionDeclaration(documentation: documentation, attributes: attributes);
            return new ObjectMethodSyntax(method with { Visibility = visibility }) { Visibility = visibility };
        }

        var varKeyword = Current.Kind == TokenKind.VarKeyword ? NextToken() : null;
        var identifier = Match(TokenKind.Identifier);
        var colon = Match(TokenKind.Colon);
        var type = ParseType();
        SyntaxToken? equals = null;
        ExpressionSyntax? initializer = null;
        if (Current.Kind == TokenKind.Equals)
        {
            equals = NextToken();
            initializer = ParseExpression();
        }

        ConsumeStatementTerminator();
        UseDocumentation(documentation);
        return new ObjectFieldSyntax(varKeyword, identifier, colon, type, equals, initializer, documentation, attributes ?? []) { Visibility = visibility };
    }

    private InterfaceMethodSyntax ParseInterfaceMember(DocumentationCommentSyntax? documentation, IReadOnlyList<AttributeSyntax>? attributes = null)
    {
        var asyncKeyword = Current.Kind == TokenKind.AsyncKeyword ? NextToken() : null;
        var fn = Match(TokenKind.FnKeyword);
        var identifier = Match(TokenKind.Identifier);
        var genericParameters = ParseOptionalGenericParameters();
        var left = Match(TokenKind.LeftParen);
        var parameters = ParseParameters();
        var right = Match(TokenKind.RightParen);
        SyntaxToken? arrow = null;
        TypeSyntax? returnType = null;
        if (Current.Kind == TokenKind.Arrow)
        {
            arrow = NextToken();
            returnType = ParseType();
        }

        ConsumeStatementTerminator();
        var method = new InterfaceMethodSyntax(asyncKeyword, fn, identifier, genericParameters, left, parameters, right, arrow, returnType, documentation, attributes ?? []);
        UseDocumentation(documentation);
        ValidateDocumentationParameters(documentation, parameters, returnType);
        return method;
    }

    private RecordDeclarationSyntax ParseRecordDeclaration(DocumentationCommentSyntax? documentation, IReadOnlyList<AttributeSyntax>? attributes = null)
    {
        var keyword = Match(TokenKind.RecordKeyword);
        var identifier = Match(TokenKind.Identifier);
        var genericParameters = ParseOptionalGenericParameters();
        var leftBrace = Match(TokenKind.LeftBrace);
        SkipNewLines();
        var members = new List<RecordMemberSyntax>();

        while (Current.Kind is not TokenKind.RightBrace and not TokenKind.EndOfFile)
        {
            SkipNewLines();
            if (Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile)
            {
                break;
            }

            var memberDocumentation = FindDocumentation(Current.Span.Start);
            var memberAttributes = Current.Kind == TokenKind.At ? ParseAttributes() : [];
            members.Add(ParseRecordMember(memberDocumentation, memberAttributes));
        }

        var rightBrace = Match(TokenKind.RightBrace);
        UseDocumentation(documentation);
        return new RecordDeclarationSyntax(keyword, identifier, genericParameters, leftBrace, members, rightBrace, documentation, attributes ?? []);
    }

    private RecordMemberSyntax ParseRecordMember(DocumentationCommentSyntax? documentation, IReadOnlyList<AttributeSyntax>? attributes = null)
    {
        var visibility = ParseMemberVisibility();
        if (Current.Kind is TokenKind.FnKeyword or TokenKind.AsyncKeyword)
        {
            var method = Current.Kind == TokenKind.AsyncKeyword
                ? ParseAsyncFunctionDeclaration(documentation: documentation, attributes: attributes)
                : ParseFunctionDeclaration(documentation: documentation, attributes: attributes);
            return new RecordMethodSyntax(method with { Visibility = visibility }) { Visibility = visibility };
        }

        if (Current.Kind != TokenKind.Identifier)
        {
            _diagnostics.ReportError(
                "P005",
                Current.Span,
                "Expected a record field or method declaration.",
                "Declare a field as 'name: Type' or begin a method with 'fn'.");
            SynchronizeToStatementBoundary();
            var missing = SyntaxToken.Missing(TokenKind.Identifier, Current.Span.Start);
            return new RecordFieldSyntax(missing, SyntaxToken.Missing(TokenKind.Colon, Current.Span.Start), new NamedTypeSyntax(missing, null, [], null, null), documentation, attributes ?? []);
        }

        var identifier = Match(TokenKind.Identifier);
        var colon = Match(TokenKind.Colon);
        var type = ParseType();
        ConsumeStatementTerminator();
        UseDocumentation(documentation);
        return new RecordFieldSyntax(identifier, colon, type, documentation, attributes ?? []) { Visibility = visibility };
    }

    private EnumDeclarationSyntax ParseEnumDeclaration(SyntaxToken? publicKeyword, DocumentationCommentSyntax? documentation, IReadOnlyList<AttributeSyntax>? attributes = null)
    {
        var enumKeyword = Match(TokenKind.EnumKeyword);
        var identifier = Match(TokenKind.Identifier);
        var leftBrace = Match(TokenKind.LeftBrace);
        SkipNewLines();
        var members = new List<EnumMemberSyntax>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (Current.Kind is not TokenKind.RightBrace and not TokenKind.EndOfFile)
        {
            SkipNewLines();
            if (Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile)
            {
                break;
            }

            var memberDocumentation = FindDocumentation(Current.Span.Start);
            var memberAttributes = Current.Kind == TokenKind.At ? ParseAttributes() : [];
            var member = Match(TokenKind.Identifier);
            if (!names.Add(member.Text))
            {
                _diagnostics.ReportError("P009", member.Span, $"Duplicate enum member '{member.Text}'.", "Use a unique name for each enum member.");
            }

            SyntaxToken? fieldsLeft = null;
            SyntaxToken? fieldsRight = null;
            IReadOnlyList<ParameterSyntax>? fields = null;
            if (Current.Kind == TokenKind.LeftParen)
            {
                fieldsLeft = NextToken();
                fields = ParseParameters();
                fieldsRight = Match(TokenKind.RightParen);
                foreach (var field in fields)
                {
                    if (field.DefaultValue is not null)
                    {
                        _diagnostics.ReportError("P018", field.DefaultValue.Span, "Enum variant fields cannot have default values.", "Pass every field when constructing the variant.");
                    }
                }
            }

            SyntaxToken? separator = null;
            if (Current.Kind is TokenKind.Comma or TokenKind.Semicolon)
            {
                separator = NextToken();
                SkipNewLines();
            }
            else if (Current.Kind is not TokenKind.RightBrace and not TokenKind.EndOfFile and not TokenKind.NewLine)
            {
                _diagnostics.ReportError("P009", Current.Span, "Expected ',' or ';' after an enum member.", "Separate enum members with ',' or ';'.");
                SynchronizeToStatementBoundary();
            }

            UseDocumentation(memberDocumentation);
            members.Add(new EnumMemberSyntax(member, separator, memberDocumentation, memberAttributes, fieldsLeft, fields, fieldsRight));
        }

        var rightBrace = Match(TokenKind.RightBrace);
        if (members.Count == 0)
        {
            _diagnostics.ReportError("P009", identifier.Span, "An enum must declare at least one member.", "Add one or more named enum members.");
        }

        UseDocumentation(documentation);
        return new EnumDeclarationSyntax(publicKeyword, enumKeyword, identifier, leftBrace, members, rightBrace, documentation, attributes ?? []);
    }

    private ReturnStatementSyntax ParseReturnStatement()
    {
        var keyword = Match(TokenKind.ReturnKeyword);
        ExpressionSyntax? expression = null;
        if (Current.Kind is not TokenKind.NewLine and not TokenKind.Semicolon and not TokenKind.RightBrace and not TokenKind.EndOfFile)
        {
            expression = ParseExpression();
        }

        ConsumeStatementTerminator();
        return new ReturnStatementSyntax(keyword, expression);
    }

    private AssertStatementSyntax ParseAssertStatement()
    {
        var keyword = Match(TokenKind.AssertKeyword);
        var condition = ParseExpression();
        SyntaxToken? comma = null;
        ExpressionSyntax? message = null;
        if (Current.Kind == TokenKind.Comma)
        {
            comma = NextToken();
            message = ParseExpression();
        }

        ConsumeStatementTerminator();
        return new AssertStatementSyntax(keyword, condition, comma, message);
    }

    private DeferStatementSyntax ParseDeferStatement()
    {
        var keyword = Match(TokenKind.DeferKeyword);
        var invocation = ParseExpression();
        if (invocation is not CallExpressionSyntax)
        {
            _diagnostics.ReportError("P010", invocation.Span, "A defer statement requires a call expression.", "Use syntax such as 'defer tcp.close(connection);'.");
        }

        ConsumeStatementTerminator();
        return new DeferStatementSyntax(keyword, invocation);
    }

    private TryStatementSyntax ParseTryStatement()
    {
        var tryKeyword = Match(TokenKind.TryKeyword);
        var tryBlock = ParseBlock();
        SkipNewLines();
        var catches = new List<CatchClauseSyntax>();
        while (Current.Kind == TokenKind.CatchKeyword)
        {
            var catchKeyword = NextToken();
            var exceptionType = ParseType();
            var identifier = Match(TokenKind.Identifier);
            var block = ParseBlock();
            catches.Add(new CatchClauseSyntax(catchKeyword, exceptionType, identifier, block));
            SkipNewLines();
        }

        FinallyClauseSyntax? finallyClause = null;
        if (Current.Kind == TokenKind.FinallyKeyword)
        {
            var finallyKeyword = NextToken();
            finallyClause = new FinallyClauseSyntax(finallyKeyword, ParseBlock());
        }

        if (catches.Count == 0 && finallyClause is null)
        {
            _diagnostics.ReportError("P010", tryKeyword.Span, "A try statement requires at least one catch or finally block.", "Add 'catch VelaRuntimeException error { ... }' or 'finally { ... }'.");
        }

        return new TryStatementSyntax(tryKeyword, tryBlock, catches, finallyClause);
    }

    private IfStatementSyntax ParseIfStatement()
    {
        var keyword = Match(TokenKind.IfKeyword);
        var condition = ParseExpression();
        var thenBlock = ParseBlock();
        ElseClauseSyntax? elseClause = null;

        SkipNewLines();
        if (Current.Kind == TokenKind.ElseKeyword)
        {
            var elseKeyword = NextToken();
            if (Current.Kind == TokenKind.IfKeyword)
            {
                // `else if` chains a conditional; the block form keeps consumers that only read Block working.
                var elseIf = ParseIfStatement();
                var chained = new BlockSyntax(
                    SyntaxToken.Missing(TokenKind.LeftBrace, elseIf.Span.Start),
                    [elseIf],
                    SyntaxToken.Missing(TokenKind.RightBrace, elseIf.Span.End));
                elseClause = new ElseClauseSyntax(elseKeyword, chained.LeftBrace, chained, elseIf);
            }
            else
            {
                var elseBlock = ParseBlock();
                elseClause = new ElseClauseSyntax(elseKeyword, elseBlock.LeftBrace, elseBlock);
            }
        }

        return new IfStatementSyntax(keyword, condition, thenBlock.LeftBrace, thenBlock, elseClause);
    }

    private ForStatementSyntax ParseForStatement()
    {
        var keyword = Match(TokenKind.ForKeyword);
        SyntaxToken identifier;
        IReadOnlyList<SyntaxToken>? bindings = null;
        SyntaxToken? leftParenthesis = null;
        SyntaxToken? rightParenthesis = null;
        if (Current.Kind == TokenKind.LeftParen)
        {
            leftParenthesis = NextToken();
            var names = ParseDestructuringNames(TokenKind.RightParen);
            rightParenthesis = Match(TokenKind.RightParen);
            bindings = names;
            identifier = names.Count > 0 ? names[0] : SyntaxToken.Missing(TokenKind.Identifier, rightParenthesis.Span.Start);
        }
        else
        {
            identifier = Match(TokenKind.Identifier);
        }

        var inKeyword = Match(TokenKind.InKeyword);
        var collection = ParseExpression();
        var body = ParseBlock();
        return new ForStatementSyntax(keyword, identifier, inKeyword, collection, body.LeftBrace, body, bindings, leftParenthesis, rightParenthesis);
    }

    private WhileStatementSyntax ParseWhileStatement()
    {
        var keyword = Match(TokenKind.WhileKeyword);
        var condition = ParseExpression();
        var body = ParseBlock();
        return new WhileStatementSyntax(keyword, condition, body.LeftBrace, body);
    }

    private BreakStatementSyntax ParseBreakStatement()
    {
        var keyword = Match(TokenKind.BreakKeyword);
        ConsumeStatementTerminator();
        return new BreakStatementSyntax(keyword);
    }

    private ContinueStatementSyntax ParseContinueStatement()
    {
        var keyword = Match(TokenKind.ContinueKeyword);
        ConsumeStatementTerminator();
        return new ContinueStatementSyntax(keyword);
    }

    private SwitchStatementSyntax ParseSwitchStatement()
    {
        var keyword = Match(TokenKind.SwitchKeyword);
        var expression = ParseExpression();
        var leftBrace = Match(TokenKind.LeftBrace);
        SkipNewLines();
        var cases = new List<SwitchCaseSyntax>();
        SwitchDefaultClauseSyntax? defaultClause = null;
        while (Current.Kind is not TokenKind.RightBrace and not TokenKind.EndOfFile)
        {
            SkipNewLines();
            if (Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile)
            {
                break;
            }

            if (Current.Kind == TokenKind.CaseKeyword)
            {
                var caseKeyword = NextToken();
                var value = ParseExpression();
                var body = ParseBlock();
                cases.Add(new SwitchCaseSyntax(caseKeyword, value, body));
                continue;
            }

            if (Current.Kind == TokenKind.DefaultKeyword)
            {
                var defaultKeyword = NextToken();
                if (defaultClause is not null)
                {
                    _diagnostics.ReportError("P008", defaultKeyword.Span, "A switch statement can contain only one 'default' clause.", "Remove the duplicate default block.");
                }

                var body = ParseBlock();
                defaultClause ??= new SwitchDefaultClauseSyntax(defaultKeyword, body);
                continue;
            }

            _diagnostics.ReportError("P008", Current.Span, "Expected 'case', 'default', or '}' in switch statement.", "Add a case block or close the switch statement.");
            SynchronizeToStatementBoundary();
        }

        var rightBrace = Match(TokenKind.RightBrace);
        return new SwitchStatementSyntax(keyword, expression, leftBrace, cases, defaultClause, rightBrace);
    }

    private MatchStatementSyntax ParseMatchStatement()
    {
        var keyword = Match(TokenKind.MatchKeyword);
        var expression = ParseExpression();
        var leftBrace = Match(TokenKind.LeftBrace);
        SkipNewLines();
        var cases = new List<MatchCaseSyntax>();
        SwitchDefaultClauseSyntax? defaultClause = null;
        var sawDefault = false;
        while (Current.Kind is not TokenKind.RightBrace and not TokenKind.EndOfFile)
        {
            SkipNewLines();
            if (Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile)
            {
                break;
            }

            if (Current.Kind == TokenKind.CaseKeyword)
            {
                var caseKeyword = NextToken();
                if (sawDefault)
                {
                    _diagnostics.ReportError("P015", caseKeyword.Span, "A match case cannot appear after the default block.", "Move the default block to the end of the match statement.");
                }

                var pattern = ParseMatchPattern();
                cases.Add(new MatchCaseSyntax(caseKeyword, pattern, ParseBlock()));
                continue;
            }

            if (Current.Kind == TokenKind.DefaultKeyword)
            {
                var defaultKeyword = NextToken();
                if (defaultClause is not null)
                {
                    _diagnostics.ReportError("P015", defaultKeyword.Span, "A match statement can contain only one default block.", "Remove the duplicate default block.");
                }

                var body = ParseBlock();
                defaultClause ??= new SwitchDefaultClauseSyntax(defaultKeyword, body);
                sawDefault = true;
                continue;
            }

            _diagnostics.ReportError("P015", Current.Span, "Expected 'case', 'default', or '}' in match statement.", "Add a pattern case or close the match statement.");
            SynchronizeToStatementBoundary();
        }

        return new MatchStatementSyntax(keyword, expression, leftBrace, cases, defaultClause, Match(TokenKind.RightBrace));
    }

    private MatchPatternSyntax ParseMatchPattern()
    {
        // Enum.Variant(bindings) is a qualified variant pattern; Enum.Member without parentheses stays a value.
        // An enum of another module may add its alias: alias.Enum.Variant(bindings).
        var moduleQualified = Current.Kind == TokenKind.Identifier
            && PeekToken(1).Kind == TokenKind.Dot
            && PeekToken(2).Kind == TokenKind.Identifier
            && PeekToken(3).Kind == TokenKind.Dot
            && PeekToken(4).Kind == TokenKind.Identifier
            && PeekToken(5).Kind == TokenKind.LeftParen;
        var qualified = moduleQualified || (Current.Kind == TokenKind.Identifier
            && PeekToken(1).Kind == TokenKind.Dot
            && PeekToken(2).Kind == TokenKind.Identifier
            && PeekToken(3).Kind == TokenKind.LeftParen);
        if (!qualified
            && !(Current.Kind == TokenKind.Identifier
                && (PeekToken(1).Kind == TokenKind.LeftParen || Current.Text is "Some" or "None" or "Ok" or "Err")))
        {
            return new ValueMatchPatternSyntax(ParseExpression());
        }

        SyntaxToken? moduleQualifier = null;
        if (moduleQualified)
        {
            moduleQualifier = NextToken();
            _ = NextToken();
        }

        SyntaxToken? qualifier = null;
        if (qualified)
        {
            qualifier = NextToken();
            _ = NextToken();
        }

        var variant = NextToken();
        SyntaxToken? left = null;
        SyntaxToken? right = null;
        var bindings = new List<SyntaxToken>();
        if (Current.Kind == TokenKind.LeftParen)
        {
            left = NextToken();
            while (Current.Kind is not TokenKind.RightParen and not TokenKind.EndOfFile)
            {
                bindings.Add(Match(TokenKind.Identifier));
                if (Current.Kind != TokenKind.Comma)
                {
                    break;
                }

                _ = NextToken();
            }

            right = Match(TokenKind.RightParen);
        }

        return new VariantMatchPatternSyntax(variant, left, bindings, right, qualifier, moduleQualifier);
    }

    private ExpressionStatementSyntax ParseExpressionStatement()
    {
        var expression = ParseExpression();
        ConsumeStatementTerminator();
        return new ExpressionStatementSyntax(expression);
    }

    private BlockSyntax ParseBlock()
    {
        var leftBrace = Match(TokenKind.LeftBrace);
        SkipNewLines();
        var statements = new List<StatementSyntax>();

        while (Current.Kind is not TokenKind.RightBrace and not TokenKind.EndOfFile)
        {
            SkipNewLines();
            if (Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile)
            {
                break;
            }

            statements.Add(ParseStatement(FindDocumentation(Current.Span.Start)));
        }

        var rightBrace = Match(TokenKind.RightBrace);
        return new BlockSyntax(leftBrace, statements, rightBrace);
    }

    private List<GenericParameterSyntax> ParseOptionalGenericParameters()
    {
        if (Current.Kind != TokenKind.Less)
        {
            return [];
        }

        _ = Match(TokenKind.Less);
        SkipNewLines();
        var parameters = new List<GenericParameterSyntax>();
        if (!AtGenericClose)
        {
            do
            {
                var identifier = Match(TokenKind.Identifier);
                SyntaxToken? colon = null;
                TypeSyntax? constraint = null;
                if (Current.Kind == TokenKind.Colon)
                {
                    colon = NextToken();
                    constraint = ParseType();
                }

                parameters.Add(new GenericParameterSyntax(identifier, colon, constraint));
                if (Current.Kind != TokenKind.Comma)
                {
                    break;
                }

                NextToken();
                SkipNewLines();
            }
            while (!AtGenericClose && Current.Kind != TokenKind.EndOfFile);
        }

        _ = MatchGenericClose();
        return parameters;
    }

    private List<ParameterSyntax> ParseParameters()
    {
        var parameters = new List<ParameterSyntax>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var sawOptional = false;
        SkipNewLines();
        if (Current.Kind == TokenKind.RightParen)
        {
            return parameters;
        }

        do
        {
            var identifier = Match(TokenKind.Identifier);
            var colon = Match(TokenKind.Colon);
            var type = ParseType();
            SyntaxToken? equals = null;
            ExpressionSyntax? defaultValue = null;
            if (Current.Kind == TokenKind.Equals)
            {
                equals = NextToken();
                defaultValue = ParseExpression();
                sawOptional = true;
            }
            else if (sawOptional)
            {
                _diagnostics.ReportError("P014", identifier.Span, $"Required parameter '{identifier.Text}' cannot follow an optional parameter.", "Move required parameters before parameters with default values.");
            }

            if (!names.Add(identifier.Text))
            {
                _diagnostics.ReportError("P014", identifier.Span, $"Duplicate parameter '{identifier.Text}'.", "Use a unique name for every parameter.");
            }

            parameters.Add(new ParameterSyntax(identifier, colon, type, equals, defaultValue));
            if (Current.Kind != TokenKind.Comma)
            {
                break;
            }

            NextToken();
            SkipNewLines();
        }
        while (Current.Kind is not TokenKind.RightParen and not TokenKind.EndOfFile);

        SkipNewLines();
        return parameters;
    }

    private (SyntaxToken? Colon, TypeSyntax? Type) ParseOptionalTypeAnnotation()
    {
        if (Current.Kind != TokenKind.Colon)
        {
            return (null, null);
        }

        var colon = NextToken();
        return (colon, ParseType());
    }

    private TypeSyntax ParseType()
    {
        if (Current.Kind == TokenKind.LeftParen)
        {
            var left = NextToken();
            var elements = new List<TypeSyntax>();
            SkipNewLines();
            do
            {
                elements.Add(ParseType());
                if (Current.Kind != TokenKind.Comma)
                {
                    break;
                }

                _ = NextToken();
                SkipNewLines();
            }
            while (Current.Kind is not TokenKind.RightParen and not TokenKind.EndOfFile);

            SkipNewLines();
            var right = Match(TokenKind.RightParen);
            if (elements.Count is < 2 or > 8)
            {
                _diagnostics.ReportError("P016", TextSpan.FromBounds(left.Span.Start, right.Span.End), "Tuple types require between two and eight elements.", "Use '(First, Second)' through an eight-element tuple.");
            }

            return new TupleTypeSyntax(left, elements, right);
        }

        if (Current.Kind == TokenKind.Identifier && string.Equals(Current.Text, "Fn", StringComparison.Ordinal))
        {
            return ParseFunctionType();
        }

        var identifier = Match(TokenKind.Identifier);
        SyntaxToken? qualifier = null;
        if (Current.Kind == TokenKind.Dot)
        {
            qualifier = identifier;
            _ = NextToken();
            identifier = Match(TokenKind.Identifier);
        }

        if (qualifier is null && string.Equals(identifier.Text, "Unit", StringComparison.Ordinal))
        {
            _diagnostics.ReportWarning("VELW001", identifier.Span, "Type 'Unit' is deprecated in user source.", "Use 'Void' for a function or method that returns no value.");
        }

        SyntaxToken? less = null;
        SyntaxToken? greater = null;
        IReadOnlyList<TypeSyntax> typeArguments = [];

        if (Current.Kind == TokenKind.Less)
        {
            less = NextToken();
            var arguments = new List<TypeSyntax>();
            SkipNewLines();
            if (!AtGenericClose)
            {
                do
                {
                    arguments.Add(ParseType());
                    if (Current.Kind != TokenKind.Comma)
                    {
                        break;
                    }

                    NextToken();
                    SkipNewLines();
                }
                while (!AtGenericClose && Current.Kind != TokenKind.EndOfFile);
            }

            greater = MatchGenericClose();
            typeArguments = arguments;
        }

        SyntaxToken? question = Current.Kind == TokenKind.Question ? NextToken() : null;
        return new NamedTypeSyntax(identifier, less, typeArguments, greater, question, qualifier);
    }

    private FunctionTypeSyntax ParseFunctionType()
    {
        var fn = Match(TokenKind.Identifier);
        var less = Match(TokenKind.Less);
        SkipNewLines();
        var leftParen = Match(TokenKind.LeftParen);
        var parameterTypes = new List<TypeSyntax>();
        SkipNewLines();
        if (Current.Kind != TokenKind.RightParen)
        {
            do
            {
                parameterTypes.Add(ParseType());
                if (Current.Kind != TokenKind.Comma)
                {
                    break;
                }

                _ = NextToken();
                SkipNewLines();
            }
            while (Current.Kind is not TokenKind.RightParen and not TokenKind.EndOfFile);
        }

        SkipNewLines();
        var rightParen = Match(TokenKind.RightParen);
        SkipNewLines();
        var comma = Match(TokenKind.Comma);
        SkipNewLines();
        var returnType = ParseType();
        SkipNewLines();
        var greater = MatchGenericClose();
        return new FunctionTypeSyntax(fn, less, leftParen, parameterTypes, rightParen, comma, returnType, greater);
    }

    private LambdaExpressionSyntax ParseLambdaExpression()
    {
        var fn = Match(TokenKind.FnKeyword);
        var leftParenthesis = Match(TokenKind.LeftParen);
        var parameters = ParseParameters();
        var rightParenthesis = Match(TokenKind.RightParen);
        var arrow = Match(TokenKind.Arrow);
        var returnType = ParseType();
        var body = ParseBlock();
        return new LambdaExpressionSyntax(fn, leftParenthesis, parameters, rightParenthesis, arrow, returnType, body);
    }

    /// <summary>
    /// Parses an expression. A range (<c>start..end</c>, <c>start..=end</c>, optional <c>step</c>) binds loosest and
    /// is parsed anywhere so that misuse outside a <c>for</c> header gets a precise semantic diagnostic.
    /// </summary>
    private ExpressionSyntax ParseExpression()
    {
        var expression = ParseAssignmentExpression();
        if (Current.Kind is not (TokenKind.DotDot or TokenKind.DotDotEquals))
        {
            return expression;
        }

        var rangeOperator = NextToken();
        var end = ParseAssignmentExpression();
        SyntaxToken? stepKeyword = null;
        ExpressionSyntax? step = null;

        // 'step' is contextual so existing programs can keep using it as a name.
        if (Current.Kind == TokenKind.Identifier && string.Equals(Current.Text, "step", StringComparison.Ordinal))
        {
            stepKeyword = NextToken();
            step = ParseAssignmentExpression();
        }

        return new RangeExpressionSyntax(expression, rangeOperator, end, stepKeyword, step);
    }

    private ExpressionSyntax ParseAssignmentExpression()
    {
        var target = ParseBinaryExpression();
        if (Current.Kind is not (TokenKind.Equals or TokenKind.PlusEquals or TokenKind.MinusEquals
            or TokenKind.StarEquals or TokenKind.SlashEquals or TokenKind.PercentEquals
            or TokenKind.AmpersandEquals or TokenKind.PipeEquals or TokenKind.CaretEquals
            or TokenKind.LessLessEquals or TokenKind.GreaterGreaterEquals))
        {
            return target;
        }

        var equals = NextToken();
        var value = ParseAssignmentExpression();
        if (target is not NameExpressionSyntax and not IndexExpressionSyntax and not MemberAccessExpressionSyntax)
        {
            _diagnostics.ReportError(
                "P006",
                target.Span,
                "The left side of an assignment must be a variable name, mutable field, or indexed collection.",
                "Assign to a variable declared with 'var', a mutable field, or an indexed collection element.");
        }

        return new AssignmentExpressionSyntax(target, equals, value);
    }

    private ExpressionSyntax ParseBinaryExpression(int parentPrecedence = 0)
    {
        ExpressionSyntax left;
        var unaryPrecedence = GetUnaryPrecedence(Current.Kind);
        if (Current.Kind == TokenKind.AwaitKeyword)
        {
            var awaitKeyword = NextToken();
            left = new AwaitExpressionSyntax(awaitKeyword, ParseBinaryExpression(UnaryPrecedence));
        }
        else if (unaryPrecedence != 0)
        {
            var operatorToken = NextToken();
            var operand = ParseBinaryExpression(unaryPrecedence);
            left = new UnaryExpressionSyntax(operatorToken, operand);
        }
        else
        {
            left = ParsePostfixExpression();
        }

        while (true)
        {
            var precedence = GetBinaryPrecedence(Current.Kind);
            if (precedence == 0 || precedence <= parentPrecedence)
            {
                break;
            }

            var operatorToken = NextToken();
            var right = ParseBinaryExpression(precedence);
            left = new BinaryExpressionSyntax(left, operatorToken, right);
        }

        return left;
    }

    private ExpressionSyntax ParsePostfixExpression()
    {
        var expression = ParsePrimaryExpression();
        while (Current.Kind == TokenKind.LeftParen || Current.Kind == TokenKind.LeftBracket || Current.Kind == TokenKind.Dot || CanParseGenericCall() || CanParseWith())
        {
            if (Current.Kind == TokenKind.Identifier)
            {
                expression = ParseWithExpression(expression);
                continue;
            }

            if (Current.Kind == TokenKind.Dot)
            {
                var dot = NextToken();
                var member = Match(TokenKind.Identifier);
                expression = new MemberAccessExpressionSyntax(expression, dot, member);
                continue;
            }

            if (Current.Kind == TokenKind.LeftBracket)
            {
                var leftBracket = NextToken();
                var index = ParseExpression();
                var rightBracket = Match(TokenKind.RightBracket);
                expression = new IndexExpressionSyntax(expression, leftBracket, index, rightBracket);
                continue;
            }

            SyntaxToken? less = null;
            SyntaxToken? greater = null;
            IReadOnlyList<TypeSyntax> typeArguments = [];
            if (Current.Kind == TokenKind.Less)
            {
                (less, typeArguments, greater) = ParseTypeArguments();
            }

            var leftParenthesis = Match(TokenKind.LeftParen);
            var arguments = new List<CallArgumentSyntax>();
            var namedArguments = new HashSet<string>(StringComparer.Ordinal);
            var sawNamedArgument = false;
            SkipNewLines();
            if (Current.Kind != TokenKind.RightParen)
            {
                do
                {
                    SyntaxToken? argumentName = null;
                    SyntaxToken? colon = null;
                    if (Current.Kind == TokenKind.Identifier && PeekToken(1).Kind == TokenKind.Colon)
                    {
                        argumentName = NextToken();
                        colon = NextToken();
                        sawNamedArgument = true;
                        if (!namedArguments.Add(argumentName.Text))
                        {
                            _diagnostics.ReportError("P014", argumentName.Span, $"Named argument '{argumentName.Text}' is supplied more than once.", "Pass each named argument only once.");
                        }
                    }
                    else if (sawNamedArgument)
                    {
                        _diagnostics.ReportError("P014", Current.Span, "A positional argument cannot follow a named argument.", "Move all positional arguments before named arguments.");
                    }

                    arguments.Add(new CallArgumentSyntax(argumentName, colon, ParseExpression()));
                    if (Current.Kind != TokenKind.Comma)
                    {
                        break;
                    }

                    NextToken();
                    SkipNewLines();
                }
                while (Current.Kind is not TokenKind.RightParen and not TokenKind.EndOfFile);
            }

            SkipNewLines();
            var rightParenthesis = Match(TokenKind.RightParen);
            expression = new CallExpressionSyntax(expression, less, typeArguments, greater, leftParenthesis, arguments, rightParenthesis);
        }

        return expression;
    }

    /// <summary>
    /// <c>with</c> is contextual, so existing programs can keep using it as a name. The first field tells the copy of a
    /// record from a block that follows an expression.
    /// </summary>
    private bool CanParseWith()
    {
        if (Current is not { Kind: TokenKind.Identifier, Text: "with" } || PeekToken(1).Kind != TokenKind.LeftBrace)
        {
            return false;
        }

        var offset = 2;
        while (PeekToken(offset).Kind == TokenKind.NewLine)
        {
            offset++;
        }

        return PeekToken(offset).Kind == TokenKind.Identifier && PeekToken(offset + 1).Kind is TokenKind.Colon or TokenKind.Equals;
    }

    private WithExpressionSyntax ParseWithExpression(ExpressionSyntax receiver)
    {
        var keyword = NextToken();
        var leftBrace = Match(TokenKind.LeftBrace);
        var fields = new List<CallArgumentSyntax>();
        SkipNewLines();
        while (Current.Kind is not TokenKind.RightBrace and not TokenKind.EndOfFile)
        {
            var name = Match(TokenKind.Identifier);
            if (Current.Kind == TokenKind.Equals)
            {
                _diagnostics.ReportError("P001", Current.Span, "Expected ':', found '='.", $"Write '{name.Text}: value'.");
                var equals = NextToken();
                fields.Add(new CallArgumentSyntax(name, new SyntaxToken(TokenKind.Colon, equals.Span, ":"), ParseExpression()));
            }
            else
            {
                fields.Add(new CallArgumentSyntax(name, Match(TokenKind.Colon), ParseExpression()));
            }

            SkipNewLines();
            if (Current.Kind != TokenKind.Comma)
            {
                break;
            }

            NextToken();
            SkipNewLines();
        }

        return new WithExpressionSyntax(receiver, keyword, leftBrace, fields, Match(TokenKind.RightBrace));
    }

    private (SyntaxToken Less, IReadOnlyList<TypeSyntax> Arguments, SyntaxToken Greater) ParseTypeArguments()
    {
        var less = Match(TokenKind.Less);
        var arguments = new List<TypeSyntax>();
        SkipNewLines();
        if (!AtGenericClose)
        {
            do
            {
                arguments.Add(ParseType());
                if (Current.Kind != TokenKind.Comma)
                {
                    break;
                }

                NextToken();
                SkipNewLines();
            }
            while (!AtGenericClose && Current.Kind != TokenKind.EndOfFile);
        }

        SkipNewLines();
        var greater = MatchGenericClose();
        return (less, arguments, greater);
    }

    private ExpressionSyntax ParsePrimaryExpression()
    {
        if (Current.Kind is TokenKind.IntegerLiteral or TokenKind.FloatLiteral or TokenKind.StringLiteral or TokenKind.TrueKeyword or TokenKind.FalseKeyword or TokenKind.NilKeyword)
        {
            return new LiteralExpressionSyntax(NextToken());
        }

        if (Current.Kind == TokenKind.FnKeyword)
        {
            return ParseLambdaExpression();
        }

        if (Current.Kind == TokenKind.InterpolatedStringStart)
        {
            return ParseInterpolatedString();
        }

        // In expression position (initializers, arguments, returns), match and if produce values.
        if (Current.Kind == TokenKind.MatchKeyword)
        {
            return ParseMatchExpression();
        }

        if (Current.Kind == TokenKind.IfKeyword)
        {
            return ParseIfExpression();
        }

        if (Current.Kind == TokenKind.Identifier)
        {
            return new NameExpressionSyntax(NextToken());
        }

        if (Current.Kind == TokenKind.LeftParen)
        {
            var left = NextToken();
            SkipNewLines();
            var first = ParseExpression();
            if (Current.Kind != TokenKind.Comma)
            {
                SkipNewLines();
                var right = Match(TokenKind.RightParen);
                return new ParenthesizedExpressionSyntax(left, first, right);
            }

            var elements = new List<ExpressionSyntax> { first };
            while (Current.Kind == TokenKind.Comma)
            {
                _ = NextToken();
                SkipNewLines();
                elements.Add(ParseExpression());
            }

            SkipNewLines();
            var tupleRight = Match(TokenKind.RightParen);
            if (elements.Count > 8)
            {
                _diagnostics.ReportError("P016", TextSpan.FromBounds(left.Span.Start, tupleRight.Span.End), "Tuple expressions support at most eight elements.", "Use a record for larger structured values.");
            }

            return new TupleExpressionSyntax(left, elements, tupleRight);
        }

        if (Current.Kind == TokenKind.LeftBracket)
        {
            var left = NextToken();
            var elements = new List<ExpressionSyntax>();
            SkipNewLines();
            if (Current.Kind != TokenKind.RightBracket)
            {
                do
                {
                    elements.Add(ParseExpression());
                    if (Current.Kind != TokenKind.Comma)
                    {
                        break;
                    }

                    NextToken();
                    SkipNewLines();
                }
                while (Current.Kind is not TokenKind.RightBracket and not TokenKind.EndOfFile);
            }

            SkipNewLines();
            var right = Match(TokenKind.RightBracket);
            return new ListExpressionSyntax(left, elements, right);
        }

        _diagnostics.ReportError(
            "P004",
            Current.Span,
            $"Expected an expression, found {GetDisplayText(Current.Kind)}.",
            "Use a literal, variable name, list, call, or parenthesized expression.");
        var unexpected = Current.Kind == TokenKind.EndOfFile ? SyntaxToken.Missing(TokenKind.Identifier, Current.Span.Start) : NextToken();
        return new LiteralExpressionSyntax(unexpected);
    }

    private MatchExpressionSyntax ParseMatchExpression()
    {
        var keyword = Match(TokenKind.MatchKeyword);
        var subject = ParseExpression();
        var leftBrace = Match(TokenKind.LeftBrace);
        SkipNewLines();
        var arms = new List<MatchArmSyntax>();
        while (Current.Kind is not TokenKind.RightBrace and not TokenKind.EndOfFile)
        {
            SyntaxToken armKeyword;
            MatchPatternSyntax? pattern = null;
            if (Current.Kind == TokenKind.CaseKeyword)
            {
                armKeyword = NextToken();
                pattern = ParseMatchPattern();
            }
            else if (Current.Kind == TokenKind.DefaultKeyword)
            {
                armKeyword = NextToken();
            }
            else
            {
                _diagnostics.ReportError("P015", Current.Span, "Expected 'case', 'default', or '}' in match expression.", "Write arms as 'case pattern => value,' or 'default => value'.");
                _ = NextToken();
                SkipNewLines();
                continue;
            }

            var arrow = Match(TokenKind.FatArrow);
            var value = ParseExpression();
            arms.Add(new MatchArmSyntax(armKeyword, pattern, arrow, value));
            SkipNewLines();
            if (Current.Kind == TokenKind.Comma)
            {
                _ = NextToken();
                SkipNewLines();
            }
            else if (Current.Kind is not TokenKind.RightBrace and not TokenKind.EndOfFile)
            {
                _diagnostics.ReportError("P015", Current.Span, "Expected ',' between match arms.", "Separate match arms with ','.");
            }
        }

        return new MatchExpressionSyntax(keyword, subject, leftBrace, arms, Match(TokenKind.RightBrace));
    }

    private IfExpressionSyntax ParseIfExpression()
    {
        var ifKeyword = Match(TokenKind.IfKeyword);
        var condition = ParseExpression();
        var whenTrue = ParseBracedValue(out _);
        SkipNewLines();
        if (Current.Kind != TokenKind.ElseKeyword)
        {
            _diagnostics.ReportError("P017", Current.Span, "An if expression requires an else branch.", "Add 'else { value }' so the expression has a value on every path.");
        }

        var elseKeyword = Match(TokenKind.ElseKeyword);
        if (Current.Kind == TokenKind.IfKeyword)
        {
            var chained = ParseIfExpression();
            return new IfExpressionSyntax(ifKeyword, condition, whenTrue, elseKeyword, chained, chained.EndToken);
        }

        var whenFalse = ParseBracedValue(out var endBrace);
        return new IfExpressionSyntax(ifKeyword, condition, whenTrue, elseKeyword, whenFalse, endBrace);
    }

    private ExpressionSyntax ParseBracedValue(out SyntaxToken rightBrace)
    {
        _ = Match(TokenKind.LeftBrace);
        SkipNewLines();
        var value = ParseExpression();
        SkipNewLines();
        rightBrace = Match(TokenKind.RightBrace);
        return value;
    }

    private InterpolatedStringExpressionSyntax ParseInterpolatedString()
    {
        var texts = new List<SyntaxToken> { NextToken() };
        var holes = new List<ExpressionSyntax>();
        while (true)
        {
            holes.Add(ParseExpression());
            if (Current.Kind == TokenKind.InterpolatedStringMiddle)
            {
                texts.Add(NextToken());
                continue;
            }

            texts.Add(Match(TokenKind.InterpolatedStringEnd));
            return new InterpolatedStringExpressionSyntax(texts, holes);
        }
    }

    private bool CanParseGenericCall()
    {
        if (Current.Kind != TokenKind.Less)
        {
            return false;
        }

        var depth = 0;
        for (var index = _position; index < _tokens.Count; index++)
        {
            var kind = _tokens[index].Kind;
            switch (kind)
            {
                case TokenKind.Less:
                    depth++;
                    break;
                case TokenKind.Greater:
                case TokenKind.GreaterOrEqual:
                    depth--;
                    if (depth == 0)
                    {
                        return index + 1 < _tokens.Count && _tokens[index + 1].Kind == TokenKind.LeftParen;
                    }

                    break;
                case TokenKind.GreaterGreater:
                case TokenKind.GreaterGreaterEquals:
                    // '>>' closes two nested generic lists ('HashMap<Text, List<Int>>(...)' calls included).
                    depth -= 2;
                    if (depth == 0)
                    {
                        return kind == TokenKind.GreaterGreater
                            && index + 1 < _tokens.Count
                            && _tokens[index + 1].Kind == TokenKind.LeftParen;
                    }

                    if (depth < 0)
                    {
                        return false;
                    }

                    break;
                case TokenKind.Identifier:
                case TokenKind.Comma:
                case TokenKind.Question:
                case TokenKind.Dot:
                    break;
                default:
                    return false;
            }
        }

        return false;
    }

    private void ConsumeStatementTerminator()
    {
        if (Current.Kind == TokenKind.Semicolon)
        {
            NextToken();
            SkipNewLines();
            return;
        }

        _diagnostics.ReportError(
            "P002",
            Current.Span,
            "Expected the end of the statement.",
            "Terminate this statement with ';'.");
        SynchronizeToStatementBoundary();
    }

    private void SynchronizeToStatementBoundary()
    {
        while (Current.Kind is not TokenKind.NewLine and not TokenKind.Semicolon and not TokenKind.RightBrace and not TokenKind.EndOfFile)
        {
            NextToken();
        }

        if (Current.Kind == TokenKind.Semicolon)
        {
            NextToken();
        }

        SkipNewLines();
    }

    /// <summary>
    /// Finds the contiguous documentation comments that end immediately before <paramref name="declarationStart"/>.
    /// Runs in O(log n) per lookup; the parser calls this for every statement and member.
    /// </summary>
    private DocumentationCommentSyntax? FindDocumentation(int declarationStart)
    {
        var last = FindLastDocumentationEndingAtOrBefore(declarationStart);
        if (last < 0 || !ContainsOnlyWhitespace(_documentation[last].Span.End, declarationStart))
        {
            return null;
        }

        var first = last;
        while (first > 0 && ContainsOnlyWhitespace(_documentation[first - 1].Span.End, _documentation[first].Span.Start))
        {
            first--;
        }

        return new DocumentationCommentSyntax(_documentation[first..(last + 1)]);
    }

    private int FindLastDocumentationEndingAtOrBefore(int position)
    {
        var low = 0;
        var high = _documentation.Length - 1;
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            if (_documentation[middle].Span.End <= position)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return high;
    }

    private bool ContainsOnlyWhitespace(int start, int end) => _source.Text.AsSpan(start, end - start).IsWhiteSpace();

    private void UseDocumentation(DocumentationCommentSyntax? documentation)
    {
        if (documentation is null)
        {
            return;
        }

        foreach (var comment in documentation.Comments)
        {
            _usedDocumentation.Add(comment.Span.Start);
        }
    }

    private void ReportOrphanDocumentation()
    {
        foreach (var comment in _documentation.Where(trivia => !_usedDocumentation.Contains(trivia.Span.Start)))
        {
            _diagnostics.ReportWarning(
                "DOC001",
                comment.Span,
                "Documentation comment does not document a declaration.",
                "Place it directly before a function, type, member, record, or enum declaration.");
        }
    }

    private void ValidateFunctionDocumentation(FunctionDeclarationSyntax function) =>
        ValidateDocumentationParameters(function.Documentation, function.Parameters, function.ReturnType);

    private void ValidateDocumentationParameters(
        DocumentationCommentSyntax? documentation,
        IReadOnlyList<ParameterSyntax> parameters,
        TypeSyntax? returnType)
    {
        if (documentation is null)
        {
            return;
        }

        foreach (var line in documentation.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("@param", StringComparison.Ordinal))
            {
                var parameterName = line["@param".Length..].Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (string.IsNullOrWhiteSpace(parameterName) || !parameters.Any(parameter => parameter.Identifier.Text == parameterName))
                {
                    _diagnostics.ReportWarning("DOC002", documentation.Span, $"Documentation parameter '{parameterName ?? string.Empty}' does not match a declared parameter.", "Use a parameter name declared by this function or method.");
                }

                continue;
            }

            if (line.StartsWith("@returns", StringComparison.Ordinal)
                && (returnType is null || returnType is NamedTypeSyntax { Identifier.Text: "Unit" or "Void" }))
            {
                _diagnostics.ReportWarning("DOC003", documentation.Span, "A Void declaration should not document a return value.", "Remove '@returns' or add a non-Void return type.");
            }
        }
    }

    private void SkipNewLines()
    {
        while (Current.Kind == TokenKind.NewLine)
        {
            NextToken();
        }
    }

    private SyntaxToken Match(TokenKind expectedKind)
    {
        if (Current.Kind == expectedKind)
        {
            return NextToken();
        }

        _diagnostics.ReportError(
            "P001",
            Current.Span,
            $"Expected {GetDisplayText(expectedKind)}, found {GetDisplayText(Current.Kind)}.",
            $"Insert {GetDisplayText(expectedKind)} here.");
        return SyntaxToken.Missing(expectedKind, Current.Span.Start);
    }

    private SyntaxToken NextToken()
    {
        if (_splitRemainder is { } remainder)
        {
            _splitRemainder = null;
            return remainder;
        }

        var current = _tokens[_position];
        if (_position < _tokens.Count - 1)
        {
            _position++;
        }

        return current;
    }

    private SyntaxToken Current => _splitRemainder ?? _tokens[_position];

    private SyntaxToken PeekToken(int offset)
    {
        if (_splitRemainder is not null)
        {
            if (offset == 0)
            {
                return _splitRemainder;
            }

            offset--;
        }

        var index = Math.Min(_position + offset, _tokens.Count - 1);
        return _tokens[index];
    }

    private bool AtGenericClose => Current.Kind is TokenKind.Greater or TokenKind.GreaterOrEqual
        or TokenKind.GreaterGreater or TokenKind.GreaterGreaterEquals;

    /// <summary>
    /// Matches the '>' that closes a generic list. In <c>List&lt;Int&gt;=</c> the lexer produced '>=', and in
    /// <c>List&lt;List&lt;Int&gt;&gt;</c> it produced '>>' (or '>>=' before an assignment), so those tokens are
    /// split: the first '>' closes the list and the remainder stays as the current token for the next close
    /// or for the surrounding expression.
    /// </summary>
    private SyntaxToken MatchGenericClose()
    {
        // The second half of a split '>>=' is a '>=' remainder, which itself splits into '>' and '='.
        if (_splitRemainder is { Kind: TokenKind.GreaterOrEqual } remainder)
        {
            _splitRemainder = new SyntaxToken(TokenKind.Equals, new TextSpan(remainder.Span.Start + 1, 1), "=");
            return new SyntaxToken(TokenKind.Greater, new TextSpan(remainder.Span.Start, 1), ">");
        }

        if (_splitRemainder is not null)
        {
            return Match(TokenKind.Greater);
        }

        switch (Current.Kind)
        {
            case TokenKind.GreaterOrEqual:
            {
                var combined = NextToken();
                _splitRemainder = new SyntaxToken(TokenKind.Equals, new TextSpan(combined.Span.Start + 1, 1), "=");
                return new SyntaxToken(TokenKind.Greater, new TextSpan(combined.Span.Start, 1), ">");
            }
            case TokenKind.GreaterGreater:
            {
                var combined = NextToken();
                _splitRemainder = new SyntaxToken(TokenKind.Greater, new TextSpan(combined.Span.Start + 1, 1), ">");
                return new SyntaxToken(TokenKind.Greater, new TextSpan(combined.Span.Start, 1), ">");
            }
            case TokenKind.GreaterGreaterEquals:
            {
                var combined = NextToken();
                _splitRemainder = new SyntaxToken(TokenKind.GreaterOrEqual, new TextSpan(combined.Span.Start + 1, 2), ">=");
                return new SyntaxToken(TokenKind.Greater, new TextSpan(combined.Span.Start, 1), ">");
            }
            default:
                return Match(TokenKind.Greater);
        }
    }

    // Binds tighter than every binary operator, so unary and await operands never absorb a binary expression.
    private const int UnaryPrecedence = 11;

    private static int GetUnaryPrecedence(TokenKind kind) => kind is TokenKind.Minus or TokenKind.Bang or TokenKind.Tilde ? UnaryPrecedence : 0;

    /// <summary>C-family precedence: ||, &amp;&amp;, |, ^, &amp;, equality, relational, shift, additive, multiplicative.</summary>
    private static int GetBinaryPrecedence(TokenKind kind) => kind switch
    {
        TokenKind.PipePipe => 1,
        TokenKind.AmpersandAmpersand => 2,
        TokenKind.Pipe => 3,
        TokenKind.Caret => 4,
        TokenKind.Ampersand => 5,
        TokenKind.EqualsEquals or TokenKind.BangEquals => 6,
        TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual => 7,
        TokenKind.LessLess or TokenKind.GreaterGreater => 8,
        TokenKind.Plus or TokenKind.Minus => 9,
        TokenKind.Star or TokenKind.Slash or TokenKind.Percent => 10,
        _ => 0
    };

    /// <summary>Describes a token kind the way it is written in Vela source, for user-facing diagnostics.</summary>
    private static string GetDisplayText(TokenKind kind) => kind switch
    {
        TokenKind.NewLine => "a new line",
        TokenKind.EndOfFile => "the end of the file",
        TokenKind.Identifier => "an identifier",
        TokenKind.IntegerLiteral => "an integer literal",
        TokenKind.FloatLiteral => "a floating-point literal",
        TokenKind.StringLiteral => "a string literal",
        TokenKind.InterpolatedStringStart => "an interpolated string",
        TokenKind.InterpolatedStringMiddle or TokenKind.InterpolatedStringEnd => "the rest of an interpolated string",
        TokenKind.BadToken => "an invalid character",
        TokenKind.Plus => "'+'",
        TokenKind.Minus => "'-'",
        TokenKind.Star => "'*'",
        TokenKind.Slash => "'/'",
        TokenKind.Percent => "'%'",
        TokenKind.PlusEquals => "'+='",
        TokenKind.MinusEquals => "'-='",
        TokenKind.StarEquals => "'*='",
        TokenKind.SlashEquals => "'/='",
        TokenKind.PercentEquals => "'%='",
        TokenKind.Equals => "'='",
        TokenKind.EqualsEquals => "'=='",
        TokenKind.BangEquals => "'!='",
        TokenKind.Bang => "'!'",
        TokenKind.AmpersandAmpersand => "'&&'",
        TokenKind.PipePipe => "'||'",
        TokenKind.Ampersand => "'&'",
        TokenKind.Pipe => "'|'",
        TokenKind.Caret => "'^'",
        TokenKind.Tilde => "'~'",
        TokenKind.AmpersandEquals => "'&='",
        TokenKind.PipeEquals => "'|='",
        TokenKind.CaretEquals => "'^='",
        TokenKind.LessLess => "'<<'",
        TokenKind.GreaterGreater => "'>>'",
        TokenKind.LessLessEquals => "'<<='",
        TokenKind.GreaterGreaterEquals => "'>>='",
        TokenKind.Less => "'<'",
        TokenKind.LessOrEqual => "'<='",
        TokenKind.Greater => "'>'",
        TokenKind.GreaterOrEqual => "'>='",
        TokenKind.Arrow => "'->'",
        TokenKind.FatArrow => "'=>'",
        TokenKind.Colon => "':'",
        TokenKind.Comma => "','",
        TokenKind.Semicolon => "';'",
        TokenKind.Dot => "'.'",
        TokenKind.DotDot => "'..'",
        TokenKind.DotDotEquals => "'..='",
        TokenKind.Question => "'?'",
        TokenKind.At => "'@'",
        TokenKind.LeftParen => "'('",
        TokenKind.RightParen => "')'",
        TokenKind.LeftBracket => "'['",
        TokenKind.RightBracket => "']'",
        TokenKind.LeftBrace => "'{'",
        TokenKind.RightBrace => "'}'",
        // Every keyword kind is named after its lowercase spelling, e.g. IfKeyword -> 'if'.
        _ => $"'{kind.ToString()[..^"Keyword".Length].ToLowerInvariant()}'"
    };
}
