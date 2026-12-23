using Vela.Core.Diagnostics;
using Vela.Core.Formatting;
using Vela.Core.Lexing;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Vela.Core.Syntax;
using Xunit;

namespace Vela.Core.Tests;

public sealed class VelaParserTests
{
    [Fact]
    public void ParseGenericFunctionAndCallCapturesGenericSyntax()
    {
        const string code = """
            record Box<T> {
                value: T;
            }

            fn identity<T>(value: T) -> T {
                return value;
            }

            var result: Box<Int> = Box<Int>(identity<Int>(1));
            """;

        var result = VelaParser.Parse(new SourceText(code, "generic.vela"));

        Assert.Empty(result.Diagnostics);
        var record = Assert.IsType<RecordDeclarationSyntax>(result.Root.Members[0]);
        Assert.Equal("T", Assert.Single(record.GenericParameters).Identifier.Text);
        var field = Assert.IsType<RecordFieldSyntax>(Assert.Single(record.Members));
        Assert.Equal("T", Assert.IsType<NamedTypeSyntax>(field.Type).Identifier.Text);

        var function = Assert.IsType<FunctionDeclarationSyntax>(result.Root.Members[1]);
        Assert.Equal("T", Assert.Single(function.GenericParameters).Identifier.Text);
        Assert.Equal("T", Assert.IsType<NamedTypeSyntax>(function.ReturnType).Identifier.Text);

        var variable = Assert.IsType<VarStatementSyntax>(result.Root.Members[2]);
        var variableType = Assert.IsType<NamedTypeSyntax>(variable.Type);
        Assert.Equal("Box", variableType.Identifier.Text);
        Assert.Equal("Int", Assert.IsType<NamedTypeSyntax>(Assert.Single(variableType.TypeArguments)).Identifier.Text);
        var call = Assert.IsType<CallExpressionSyntax>(variable.Initializer);
        Assert.Equal("Int", Assert.IsType<NamedTypeSyntax>(Assert.Single(call.TypeArguments)).Identifier.Text);
    }

    [Fact]
    public void ParseBraceBlocksIgnoresLeadingWhitespace()
    {
        const string code = "fn main() -> Int {\n  let value: Int = 1;\n    if value == 1 {\n print(value);\n    }\n  return 0;\n}\n";

        var result = VelaParser.Parse(new SourceText(code, "braces.vela"));

        Assert.Empty(result.Diagnostics);
        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(result.Root.Members));
        Assert.Equal(3, function.Body.Statements.Count);
        Assert.IsType<IfStatementSyntax>(function.Body.Statements[1]);
    }

    [Fact]
    public void ParseMissingSemicolonReportsParserDiagnostic()
    {
        const string code = "fn main() -> Int {\n    let value: Int = 1\n    return value;\n}\n";

        var result = VelaParser.Parse(new SourceText(code, "semicolon.vela"));

        var diagnostic = Assert.Single(result.Diagnostics, static item => item.Code == "P002");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(new TextLocation("semicolon.vela", 2, 23), new SourceText(code, "semicolon.vela").GetLocation(diagnostic.Span));
    }

    [Fact]
    public void ParseIncludeAndObjectDeclarationsCaptureBraceSyntax()
    {
        const string code = """
            include vela.math as math;

            interface Printable {
                fn render() -> Text;
            }

            class Counter(start: Int = 0) implements Printable {
                var value: Int = start;
                fn render() -> Text {
                    return "Counter";
                }
            }
            """;

        var result = VelaParser.Parse(new SourceText(code, "objects.vela"));

        Assert.Empty(result.Diagnostics);
        var include = Assert.IsType<IncludeDirectiveSyntax>(result.Root.Members[0]);
        Assert.Equal("vela.math", include.PackageName);
        Assert.Equal("math", include.Alias!.Text);
        var contract = Assert.IsType<ObjectDeclarationSyntax>(result.Root.Members[1]);
        Assert.Equal(ObjectDeclarationKind.Interface, contract.Kind);
        var implementation = Assert.IsType<ObjectDeclarationSyntax>(result.Root.Members[2]);
        Assert.Equal(ObjectDeclarationKind.Class, implementation.Kind);
        Assert.Equal("Printable", Assert.IsType<NamedTypeSyntax>(Assert.Single(implementation.ImplementedInterfaces)).Identifier.Text);
    }

    [Fact]
    public void ParseInvalidCharacterReportsSourceMappedLexerDiagnostic()
    {
        const string code = "let value = $;";
        var source = new SourceText(code, "invalid-character.vela");

        var result = VelaParser.Parse(source);

        var diagnostic = Assert.Single(result.Diagnostics, static item => item.Code == "L001");
        Assert.Equal(12, diagnostic.Span.Start);
        Assert.Equal(1, diagnostic.Span.Length);

        var rendered = DiagnosticFormatter.Format(source, diagnostic);
        Assert.Contains("invalid-character.vela:1:13", rendered, StringComparison.Ordinal);
        Assert.Contains("Unexpected character '$'.", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseMultipleIndependentErrorsRecoversAndContinuesParsing()
    {
        const string code = "fn bad(value Int) {\n  return $;\n  print(1, );\n  print(;\n}\nlet = 42;\n";

        var result = VelaParser.Parse(new SourceText(code, "recovery.vela"));

        Assert.True(result.HasErrors);
        Assert.Equal(2, result.Root.Members.Count);
        // One message for each mistake: the missing ':', the '$', the missing argument and the missing name.
        Assert.Equal(["L001", "P001", "P004", "P001"], result.Diagnostics.Select(static item => item.Code));
    }

    [Fact]
    public void ParseAssertionCapturesConditionAndMessage()
    {
        const string code = "fn main() -> Int {\n    assert 4 > 0, \"positive\";\n    return 0;\n}\n";

        var result = VelaParser.Parse(new SourceText(code, "assertion.vela"));

        Assert.Empty(result.Diagnostics);
        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(result.Root.Members));
        var assertion = Assert.IsType<AssertStatementSyntax>(function.Body.Statements[0]);
        Assert.IsType<BinaryExpressionSyntax>(assertion.Condition);
        var message = Assert.IsType<LiteralExpressionSyntax>(assertion.Message);
        Assert.Equal("positive", message.LiteralToken.Value);
    }

    [Fact]
    public void ParseCollectionsCapturesGenericConstructionIndexingAndIteration()
    {
        const string code = "fn main() -> Int {\n    var values = Vector<Int>(4);\n    values[0] = 7;\n    for value in values {\n        print(value);\n    }\n    return 0;\n}\n";

        var result = VelaParser.Parse(new SourceText(code, "collections.vela"));

        Assert.Empty(result.Diagnostics);
        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(result.Root.Members));
        var variable = Assert.IsType<VarStatementSyntax>(function.Body.Statements[0]);
        var construction = Assert.IsType<CallExpressionSyntax>(variable.Initializer);
        Assert.Equal("Int", Assert.IsType<NamedTypeSyntax>(Assert.Single(construction.TypeArguments)).Identifier.Text);

        var assignment = Assert.IsType<ExpressionStatementSyntax>(function.Body.Statements[1]);
        Assert.IsType<IndexExpressionSyntax>(Assert.IsType<AssignmentExpressionSyntax>(assignment.Expression).Target);

        var loop = Assert.IsType<ForStatementSyntax>(function.Body.Statements[2]);
        Assert.Equal("value", loop.Identifier.Text);
        Assert.IsType<NameExpressionSyntax>(loop.Collection);
    }

    [Fact]
    public void ParseWhileLoopControlAndSwitchCapturesBraceBasedControlFlow()
    {
        const string code = """
            fn main() -> Int {
                var value: Int = 0;
                while value < 10 {
                    value = value + 1;
                    if value == 3 {
                        continue;
                    }
                    if value == 8 {
                        break;
                    }
                }
                switch value {
                    case 8 {
                        print("stopped");
                    }
                    default {
                        print("other");
                    }
                }
                return value;
            }
            """;

        var result = VelaParser.Parse(new SourceText(code, "control-flow.vela"));

        Assert.Empty(result.Diagnostics);
        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(result.Root.Members));
        var loop = Assert.IsType<WhileStatementSyntax>(function.Body.Statements[1]);
        Assert.IsType<ContinueStatementSyntax>(Assert.IsType<IfStatementSyntax>(loop.Body.Statements[1]).ThenBlock.Statements[0]);
        Assert.IsType<BreakStatementSyntax>(Assert.IsType<IfStatementSyntax>(loop.Body.Statements[2]).ThenBlock.Statements[0]);
        var selection = Assert.IsType<SwitchStatementSyntax>(function.Body.Statements[2]);
        Assert.Single(selection.Cases);
        Assert.NotNull(selection.DefaultClause);
    }

    [Fact]
    public void ParseDuplicateSwitchDefaultReportsDiagnostic()
    {
        const string code = "switch 1 { default { print(\"first\"); } default { print(\"second\"); } }";

        var result = VelaParser.Parse(new SourceText(code, "duplicate-default.vela"));

        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == "P008");
    }

    [Fact]
    public void LexerPreservesNestedAndDocumentationCommentsWithoutChangingGrammarTokens()
    {
        const string code = "/* outer /* inner */ outer */\n/// Adds two values.\n/// @param left First value.\nfn add(left: Int, right: Int) -> Int { return left + right; }\n";

        var result = new VelaLexer(new SourceText(code, "comments.vela")).Lex();

        Assert.Empty(result.Diagnostics);
        Assert.Equal(3, result.Trivia.Count);
        Assert.Equal(SyntaxTriviaKind.BlockComment, result.Trivia[0].Kind);
        Assert.All(result.Trivia.Skip(1), static trivia => Assert.True(trivia.IsDocumentation));
        Assert.DoesNotContain(result.Tokens, static token => token.Text.Contains("Adds", StringComparison.Ordinal));

        var parsed = VelaParser.Parse(new SourceText(code, "comments.vela"));
        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(parsed.Root.Members));
        Assert.NotNull(function.Documentation);
        Assert.Contains("Adds two values.", function.Documentation!.Text, StringComparison.Ordinal);
        Assert.Empty(parsed.Diagnostics);
    }

    [Fact]
    public void ParseDocumentationAndEnumsAttachMetadataAndValidateKnownTags()
    {
        const string code = "/// @param missing Not a declared argument.\nfn run(value: Int) -> Void { return; }\n\n/** A lifecycle. */\nenum State { /// Ready state.\nReady,\nRunning;\n}\n";

        var result = VelaParser.Parse(new SourceText(code, "enum-docs.vela"));

        var function = Assert.IsType<FunctionDeclarationSyntax>(result.Root.Members[0]);
        var declaration = Assert.IsType<EnumDeclarationSyntax>(result.Root.Members[1]);
        Assert.NotNull(function.Documentation);
        Assert.Equal("A lifecycle.", declaration.Documentation!.Text);
        Assert.NotNull(declaration.Members[0].Documentation);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == "DOC002");
        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ParseDocumentationGroupsOnlyAdjacentCommentsAndReportsOrphans()
    {
        const string code = """
            /// First line.
            /// Second line.
            fn first() -> Void { return; }

            /// Detached by a regular comment.
            // plain comment
            fn second() -> Void { return; }
            /// Third.
            fn third() -> Void { return; }
            """;

        var result = VelaParser.Parse(new SourceText(code, "doc-groups.vela"));

        var functions = result.Root.Members.OfType<FunctionDeclarationSyntax>().ToArray();
        Assert.Equal("First line.\nSecond line.", functions[0].Documentation!.Text);
        Assert.Null(functions[1].Documentation);
        Assert.Equal("Third.", functions[2].Documentation!.Text);
        var orphan = Assert.Single(result.Diagnostics, static diagnostic => diagnostic.Code == "DOC001");
        Assert.Equal(code.IndexOf("/// Detached", StringComparison.Ordinal), orphan.Span.Start);
    }

    [Fact]
    public void ParseErrorsDescribeTokensAsWrittenInSource()
    {
        var result = VelaParser.Parse(new SourceText("fn main() -> Int { while true if { } return 0; }", "while-if.vela"));

        var diagnostic = result.Diagnostics.First(static item => item.Code == "P001");
        Assert.Equal("Expected '{', found 'if'.", diagnostic.Message);
        Assert.Equal("Insert '{' here.", diagnostic.Help);
    }

    [Fact]
    public void ParseLogicalOperatorsUseCPrecedence()
    {
        var result = VelaParser.Parse(new SourceText("let value = !a || b && c == d;", "logical.vela"));

        Assert.Empty(result.Diagnostics);
        var let = Assert.IsType<LetStatementSyntax>(result.Root.Members[0]);
        var or = Assert.IsType<BinaryExpressionSyntax>(let.Initializer);
        Assert.Equal(TokenKind.PipePipe, or.OperatorToken.Kind);
        Assert.Equal(TokenKind.Bang, Assert.IsType<UnaryExpressionSyntax>(or.Left).OperatorToken.Kind);
        var and = Assert.IsType<BinaryExpressionSyntax>(or.Right);
        Assert.Equal(TokenKind.AmpersandAmpersand, and.OperatorToken.Kind);
        Assert.Equal(TokenKind.EqualsEquals, Assert.IsType<BinaryExpressionSyntax>(and.Right).OperatorToken.Kind);
    }

    [Fact]
    public void ParseElseIfChainsConditionals()
    {
        var result = VelaParser.Parse(new SourceText(
            "fn grade(score: Int) -> Text { if score >= 90 { return \"A\"; } else if score >= 80 { return \"B\"; } else { return \"C\"; } }",
            "else-if.vela"));

        Assert.Empty(result.Diagnostics);
        var function = Assert.IsType<FunctionDeclarationSyntax>(result.Root.Members[0]);
        var outer = Assert.IsType<IfStatementSyntax>(function.Body.Statements[0]);
        var elseIf = Assert.IsType<IfStatementSyntax>(outer.ElseClause!.ElseIf);
        Assert.Same(elseIf, Assert.Single(outer.ElseClause.Block.Statements));
        Assert.NotNull(elseIf.ElseClause);
        Assert.Null(elseIf.ElseClause!.ElseIf);
    }

    [Fact]
    public void ParseUnterminatedBlockCommentReportsLexerDiagnostic()
    {
        var result = VelaParser.Parse(new SourceText("/* never closes", "unterminated-comment.vela"));

        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == "L009");
    }

    [Fact]
    public void ParseDeferAndTypedTryCatchFinallyCapturesBlockStructure()
    {
        const string code = """
            fn main() -> Int {
                defer cleanup(1);
                try {
                    return 0;
                }
                catch VelaIoException error {
                    print(error.message);
                    return 1;
                }
                finally {
                    print("finished");
                }
            }
            """;

        var result = VelaParser.Parse(new SourceText(code, "exceptions.vela"));

        Assert.Empty(result.Diagnostics);
        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(result.Root.Members));
        var defer = Assert.IsType<DeferStatementSyntax>(function.Body.Statements[0]);
        Assert.IsType<CallExpressionSyntax>(defer.Invocation);
        var protectedStatement = Assert.IsType<TryStatementSyntax>(function.Body.Statements[1]);
        var handler = Assert.Single(protectedStatement.Catches);
        Assert.Equal("VelaIoException", Assert.IsType<NamedTypeSyntax>(handler.ExceptionType).Identifier.Text);
        Assert.Equal("error", handler.Identifier.Text);
        Assert.NotNull(protectedStatement.FinallyClause);
    }

    [Fact]
    public void ParseAsyncFunctionAndAwaitCapturesFutureSyntax()
    {
        const string code = """
            async fn load() -> Int {
                let value = await fetch();
                return value;
            }
            """;

        var result = VelaParser.Parse(new SourceText(code, "async.vela"));

        Assert.Empty(result.Diagnostics);
        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(result.Root.Members));
        Assert.NotNull(function.AsyncKeyword);
        var variable = Assert.IsType<LetStatementSyntax>(function.Body.Statements[0]);
        Assert.IsType<AwaitExpressionSyntax>(variable.Initializer);
    }

    [Fact]
    public void ParseProductivitySyntaxCapturesConstructorsArgumentsMatchDestructuringAndAttributes()
    {
        const string code = """
            interface Named {
                fn name() -> Text;
            }

            interface Resettable {
                fn reset() -> Void;
            }

            @since("0.2.0")
            class Worker(name: Text, count: Int = 1) implements Named, Resettable {
                var value: Int = count;
                fn name() -> Text { return name; }
                fn reset() -> Void { self.value = 0; }
            }

            fn use(value: Int, scale: Int = value + 1) -> Int {
                let (left, right) = (value, scale);
                return left + right;
            }

            fn main() -> Void {
                let worker = Worker(count: 2, name: "vela");
                match try_unbox<Int>(2) {
                    case Some(value) { print(value); }
                    case None { print("none"); }
                }
            }
            """;

        var result = VelaParser.Parse(new SourceText(code, "productivity.vela"));

        Assert.Empty(result.Diagnostics);
        var worker = Assert.IsType<ObjectDeclarationSyntax>(result.Root.Members[2]);
        Assert.Equal(2, worker.ConstructorParameters.Count);
        Assert.Equal(2, worker.ImplementedInterfaces.Count);
        Assert.Single(worker.Attributes!);
        Assert.True(worker.ConstructorParameters[1].IsOptional);

        var use = Assert.IsType<FunctionDeclarationSyntax>(result.Root.Members[3]);
        Assert.IsType<TupleDestructuringStatementSyntax>(use.Body.Statements[0]);
        var main = Assert.IsType<FunctionDeclarationSyntax>(result.Root.Members[4]);
        var construction = Assert.IsType<CallExpressionSyntax>(Assert.IsType<LetStatementSyntax>(main.Body.Statements[0]).Initializer);
        Assert.All(construction.Arguments, static argument => Assert.True(argument.IsNamed));
        Assert.IsType<MatchStatementSyntax>(main.Body.Statements[1]);
    }

    [Fact]
    public void ParsesFunctionTypeAndParameterlessLambda()
    {
        const string code = """
            fn main() -> Void {
                let handler: Fn<(), Void> = fn() -> Void {
                    return;
                };
            }
            """;

        var result = VelaParser.Parse(new SourceText(code, "callback.vela"));
        Assert.Empty(result.Diagnostics);
        var main = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(result.Root.Members));
        var declaration = Assert.IsType<LetStatementSyntax>(Assert.Single(main.Body.Statements));
        Assert.IsType<FunctionTypeSyntax>(declaration.Type);
        Assert.IsType<LambdaExpressionSyntax>(declaration.Initializer);
    }

    [Theory]
    [InlineData("Fn<(Int), Int>?")]
    [InlineData("Fn<(Fn<(), Int>?), List<Int>>?")]
    [InlineData("(Int, Text)?")]
    [InlineData("Option<(Int, Fn<(), Vector<Int>>?)?>")]
    public void AFunctionOrTupleTypeCanBeOptional(string type)
    {
        var code = $"fn run(value: {type}) -> {type} {{\n    return value;\n}}\n";

        var result = VelaParser.Parse(new SourceText(code, "optional.vela"));

        Assert.Empty(result.Diagnostics);
        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(result.Root.Members));
        Assert.Equal(type, code.Substring(function.ReturnType!.Span.Start, function.ReturnType.Span.Length));
        Assert.Equal(code, VelaFormatter.Format(new SourceText(code)));
    }

    [Theory]
    [InlineData("class Missing { }", "P013")]
    [InlineData("fn bad(first: Int = 1, second: Int) -> Int { return second; }", "P014")]
    [InlineData("fn bad() -> Void { print(first: 1, 2); }", "P014")]
    [InlineData("@experimental\nlet value = 1;", "P012")]
    [InlineData("let (value, value) = (1, 2);", "P016")]
    public void ParseInvalidProductivitySyntaxReportsStableDiagnostic(string code, string expectedCode)
    {
        var result = VelaParser.Parse(new SourceText(code, "invalid-productivity.vela"));

        var diagnostic = Assert.Single(result.Diagnostics, item => item.Code == expectedCode);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Span.Length > 0);
        Assert.False(string.IsNullOrWhiteSpace(diagnostic.Help));
    }
}
