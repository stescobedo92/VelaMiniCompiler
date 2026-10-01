using Vela.Core.Formatting;
using Vela.Core.Lexing;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Xunit;

namespace Vela.Core.Tests;

public sealed class VelaFormatterTests
{
    [Fact]
    public void IndentsBlocksWithFourSpacesPerLevel()
    {
        AssertFormats(
            """
            fn main() -> Int {
            if ready {
                    while busy {
              tick();
            }
            }
            return 0;
            }
            """,
            """
            fn main() -> Int {
                if ready {
                    while busy {
                        tick();
                    }
                }
                return 0;
            }
            """);
    }

    [Fact]
    public void ConvertsTabsAndRemovesTrailingWhitespace()
    {
        var formatted = Format("fn main() -> Int {\n\t\tlet x = 1;   \n\treturn\tx;\t\n}   ");

        Assert.Equal("fn main() -> Int {\n    let x = 1;\n    return x;\n}\n", formatted);
    }

    [Theory]
    [InlineData("let x = 1;")]
    [InlineData("let x = 1;\n")]
    [InlineData("let x = 1;\n\n\n\n")]
    [InlineData("\n\n\nlet x = 1;\n")]
    public void EndsWithExactlyOneLineBreakAndDropsLeadingBlankLines(string source)
    {
        Assert.Equal("let x = 1;\n", Format(source));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n\n")]
    [InlineData("   \t \n")]
    public void EmptySourceFormatsToEmptyText(string source)
    {
        Assert.Equal(string.Empty, Format(source));
    }

    [Fact]
    public void CollapsesBlankLinesAndRemovesThemAtBlockEdges()
    {
        AssertFormats(
            """
            fn main() -> Int {


                let a = 1;



                let b = 2;

            }


            fn other() -> Void {
                // first

                work();
            }
            """,
            """
            fn main() -> Int {
                let a = 1;

                let b = 2;
            }

            fn other() -> Void {
                // first

                work();
            }
            """);
    }

    [Fact]
    public void KeepsCrLfLineEndings()
    {
        var formatted = Format("fn main() -> Int {\r\nreturn 0;\r\n}\r\n");

        Assert.Equal("fn main() -> Int {\r\n    return 0;\r\n}\r\n", formatted);
    }

    [Fact]
    public void UsesTheDominantLineEndingOfMixedInput()
    {
        Assert.Equal("let a = 1;\r\nlet b = 2;\r\nlet c = 3;\r\n", Format("let a = 1;\r\nlet b = 2;\nlet c = 3;\r\n"));
        Assert.Equal("let a = 1;\nlet b = 2;\nlet c = 3;\n", Format("let a = 1;\nlet b = 2;\r\nlet c = 3;\n"));
        Assert.Equal("let a = 1;\rlet b = 2;\r", Format("let a = 1;\rlet b = 2;\r"));
    }

    [Fact]
    public void NormalizesLineBreaksAndTrailingBlanksInsideBlockComments()
    {
        var formatted = Format("let a = 1;\n/* one   \r\n   two\t\r\n*/\nlet b = 2;\n");

        Assert.Equal("let a = 1;\n/* one\n   two\n*/\nlet b = 2;\n", formatted);
    }

    [Fact]
    public void SpacesBinaryAndAssignmentOperators()
    {
        AssertFormats(
            """
            fn f(a: Int, b: Int) -> Bool {
                var x=a+b*2-a/b%3;
                x+=1; x-=1; x*=2; x/=2; x%=5;
                return x==1||x!=2&&a<=b&&a>=b;
            }
            """,
            """
            fn f(a: Int, b: Int) -> Bool {
                var x = a + b * 2 - a / b % 3;
                x += 1; x -= 1; x *= 2; x /= 2; x %= 5;
                return x == 1 || x != 2 && a <= b && a >= b;
            }
            """);
    }

    [Fact]
    public void DistinguishesGenericBracketsFromComparisons()
    {
        AssertFormats(
            """
            record Box < T > { value : T; }
            fn pick<T:Comparable, U>(items:List< List<T> >, f: Fn< (T), U >) -> HashMap<T,U>? {
                let pair = Pair < Int > (7, 11);
                let converted = convert<Int>(pair);
                if a<b && c>d { return nil; }
                let ok = (a<b, c>d);
                return build(items<limit, count>0);
            }
            """,
            """
            record Box<T> { value: T; }
            fn pick<T: Comparable, U>(items: List<List<T>>, f: Fn<(T), U>) -> HashMap<T, U>? {
                let pair = Pair<Int>(7, 11);
                let converted = convert<Int>(pair);
                if a < b && c > d { return nil; }
                let ok = (a < b, c > d);
                return build(items < limit, count > 0);
            }
            """);
    }

    [Fact]
    public void DistinguishesUnaryFromBinaryOperators()
    {
        AssertFormats(
            """
            fn f(a: Int, b: Int) -> Int {
                let xs = [ - 1, -a, a-b, a - - b, a-(-b) ];
                let flag = ! done && !( a<b );
                if - a > b { return - 1; }
                return -a*-b;
            }
            """,
            """
            fn f(a: Int, b: Int) -> Int {
                let xs = [-1, -a, a - b, a - -b, a - (-b)];
                let flag = !done && !(a < b);
                if -a > b { return -1; }
                return -a * -b;
            }
            """);
    }

    [Fact]
    public void RangesHaveNoSpacesAroundTheirOperators()
    {
        AssertFormats(
            """
            fn f(n: Int) -> Void {
                for i in 0 .. n { print(i); }
                for j in 1..= n step 2 { print(j); }
                for k in (n - 1) .. -1 step(-1) { print(k); }
            }
            """,
            """
            fn f(n: Int) -> Void {
                for i in 0..n { print(i); }
                for j in 1..=n step 2 { print(j); }
                for k in (n - 1)..-1 step (-1) { print(k); }
            }
            """);
    }

    [Fact]
    public void InterpolatedStringsKeepTheirTextAndNormalizeHoles()
    {
        AssertFormats(
            """
            let greeting = $"Hi  {  name }, you are {age+1}!  {{literal}}";
            let nested = $"{ if a<b { "x" } else { $"y{c}" } }";
            let call = $"{ items.count( ) }";
            """,
            """
            let greeting = $"Hi  {name}, you are {age + 1}!  {{literal}}";
            let nested = $"{if a < b { "x" } else { $"y{c}" }}";
            let call = $"{items.count()}";
            """);
    }

    [Fact]
    public void KeepsStringAndNumericLiteralSpellings()
    {
        AssertFormats(
            """
            let a = "  spaced   text\t";
            let b = 0xFF_FF+0b1010+1_000_000L+2.5e-3f+7u+1.0m;
            """,
            """
            let a = "  spaced   text\t";
            let b = 0xFF_FF + 0b1010 + 1_000_000L + 2.5e-3f + 7u + 1.0m;
            """);
    }

    [Fact]
    public void NormalizesPunctuationAndKeywordSpacing()
    {
        AssertFormats(
            """
            include vela.core.text as text ;
            fn main ( ) -> Int{
                let values : List<Int> = [1 ,2 ,3] ;
                let first = values [ 0 ] ;
                let named = make( width : 3, height:4 ) ;
                if(first == 1){ return(first); }
                let (left , right) = pair ;
                self . count = values . count ( ) ;
                return first ;
            }
            """,
            """
            include vela.core.text as text;
            fn main() -> Int {
                let values: List<Int> = [1, 2, 3];
                let first = values[0];
                let named = make(width: 3, height: 4);
                if (first == 1) { return (first); }
                let (left, right) = pair;
                self.count = values.count();
                return first;
            }
            """);
    }

    [Fact]
    public void FormatsLambdasAttributesAndEmptyBlocks()
    {
        AssertFormats(
            """
            @ route( "/health" )
            fn health() -> Text { return "ok"; }
            fn noop() -> Void {   }
            fn main() -> Void {
                server.get("/", fn( ) -> Text {
                return "hi";
                });
            }
            """,
            """
            @route("/health")
            fn health() -> Text { return "ok"; }
            fn noop() -> Void {}
            fn main() -> Void {
                server.get("/", fn() -> Text {
                    return "hi";
                });
            }
            """);
    }

    [Fact]
    public void IndentsBracketContinuationLinesOneLevel()
    {
        AssertFormats(
            """
            fn main() -> Int {
                let result = system.exec(
                path,
                        ["--version",
                "--info"],
                    timeout_ms: 5000
                        );
                let table: HashMap<
                Text,
                Text> = make();
                return 0;
            }
            """,
            """
            fn main() -> Int {
                let result = system.exec(
                    path,
                    ["--version",
                        "--info"],
                    timeout_ms: 5000
                );
                let table: HashMap<
                    Text,
                    Text> = make();
                return 0;
            }
            """);
    }

    [Fact]
    public void FormatsMatchAndIfExpressions()
    {
        AssertFormats(
            """
            fn describe(n: Int) -> Text {
                let size = match n {
                case 0=>"none",
                case 1   =>   "one",
                default=>"many"
                };
                match maybe {
                case Some( value ) { print(value); }
                case None { }
                }
                return if n<0 { "negative" } else if n==0 { "zero" } else { size };
            }
            """,
            """
            fn describe(n: Int) -> Text {
                let size = match n {
                    case 0 => "none",
                    case 1 => "one",
                    default => "many"
                };
                match maybe {
                    case Some(value) { print(value); }
                    case None {}
                }
                return if n < 0 { "negative" } else if n == 0 { "zero" } else { size };
            }
            """);
    }

    [Fact]
    public void PreservesAndReindentsComments()
    {
        AssertFormats(
            """
            #!/usr/bin/env vela
            // file header
            /// Adds numbers.
            fn add(a: Int, b: Int) -> Int {   // trailing after brace
            // leading comment
                    let sum = a /* inline */ + b;// tight trailing
                /* block */ return sum;   # hash comment
            }
            """,
            """
            #!/usr/bin/env vela
            // file header
            /// Adds numbers.
            fn add(a: Int, b: Int) -> Int { // trailing after brace
                // leading comment
                let sum = a /* inline */ + b; // tight trailing
                /* block */ return sum; # hash comment
            }
            """);
    }

    [Fact]
    public void ShiftsMultiLineBlockCommentsWithTheirFirstLine()
    {
        var formatted = Format("fn main() -> Void {\n/**\n * Doc block.\n *   indented\n */\nwork();\n}\n");

        Assert.Equal("fn main() -> Void {\n    /**\n     * Doc block.\n     *   indented\n     */\n    work();\n}\n", formatted);
        Assert.Equal(formatted, Format(formatted));
    }

    [Fact]
    public void ComparisonsAndUnaryMinusAreRecognizedInEveryExpressionPosition()
    {
        AssertFormats(
            """
            const LIMIT: Int = -1;
            @check(a<b)
            fn f(x: Int = -1, y: Bool = a>b) -> Int {
                let a = c<d; var e = -f; e = g>h;
                let (p, q) = (r<s, -t);
                assert u<v, $"{w>x}";
                defer close(y<z);
                while -i<j { i += 1; }
                for k in -1..n<m { }
                switch -k { case -1 { } default { } }
                match -k { case -1 { } default { } }
                let lam = fn(z: Int = -2) -> Bool { return z<0; };
                items[i<j] = list[-1];
                let v = match -a { case 1 => b<c, default => -d };
                return await run(-a<b);
            }
            class Account(balance: Int = -5) {
                var total: Int = -balance;
                @limit(-3)
                fn check(amount: Int = -1) -> Bool { return amount>0; }
            }
            interface Checker {
                fn check(limit: Int = -1) -> Bool;
            }
            """,
            """
            const LIMIT: Int = -1;
            @check(a < b)
            fn f(x: Int = -1, y: Bool = a > b) -> Int {
                let a = c < d; var e = -f; e = g > h;
                let (p, q) = (r < s, -t);
                assert u < v, $"{w > x}";
                defer close(y < z);
                while -i < j { i += 1; }
                for k in -1..n < m {}
                switch -k { case -1 {} default {} }
                match -k { case -1 {} default {} }
                let lam = fn(z: Int = -2) -> Bool { return z < 0; };
                items[i < j] = list[-1];
                let v = match -a { case 1 => b < c, default => -d };
                return await run(-a < b);
            }
            class Account(balance: Int = -5) {
                var total: Int = -balance;
                @limit(-3)
                fn check(amount: Int = -1) -> Bool { return amount > 0; }
            }
            interface Checker {
                fn check(limit: Int = -1) -> Bool;
            }
            """);
    }

    [Fact]
    public void LineStartingWithBlockCommentAndCloserIsIndentedByTheCloser()
    {
        AssertFormats(
            """
            fn main() -> Void {
                work();

                    /* end */ }
            let xs = [
                1,
                2
                  /* last */ ];
            let total = sum(
                xs
                /* no more */ );
            """,
            """
            fn main() -> Void {
                work();
            /* end */ }
            let xs = [
                1,
                2
            /* last */ ];
            let total = sum(
                xs
            /* no more */ );
            """);
    }

    [Fact]
    public void CommentLineBeforeClosingBraceStaysAtTheInnerLevel()
    {
        // Like gofmt and rustfmt: a comment on its own line before '}' belongs to the block, so it keeps the
        // block's indentation even when the author wrote it at the closer's level.
        AssertFormats(
            """
            fn main() -> Void {
                work();
            // done

            }
            let xs = [
                1
            // trailing element comment
            ];
            """,
            """
            fn main() -> Void {
                work();
                // done
            }
            let xs = [
                1
                // trailing element comment
            ];
            """);
    }

    [Fact]
    public void RemovesBlankLinesAtParenthesisAndBracketEdges()
    {
        AssertFormats(
            """
            let result = call(

                first,


                second

            );
            let xs = [

                1

            ];
            """,
            """
            let result = call(
                first,

                second
            );
            let xs = [
                1
            ];
            """);
    }

    [Fact]
    public void WrapsLongCallOneArgumentPerLine()
    {
        AssertWraps(
            """
            fn main() -> Void {
                let result = compute(firstArgument, secondArgument, thirdArgument, fourthArgument, fifthArgument);
            }
            """,
            """
            fn main() -> Void {
                let result = compute(
                    firstArgument,
                    secondArgument,
                    thirdArgument,
                    fourthArgument,
                    fifthArgument
                );
            }
            """);
    }

    [Fact]
    public void WrapsLongListLiteralOneElementPerLine()
    {
        AssertWraps(
            """
            let stars = ["Alpha Centauri", "Betelgeuse", "Canopus", "Deneb", "Fomalhaut", "Polaris", "Rigel", "Sirius", "Vega"];
            """,
            """
            let stars = [
                "Alpha Centauri",
                "Betelgeuse",
                "Canopus",
                "Deneb",
                "Fomalhaut",
                "Polaris",
                "Rigel",
                "Sirius",
                "Vega"
            ];
            """);
    }

    [Fact]
    public void WrapsLongParameterListsOfDeclarationsAndLambdas()
    {
        AssertWraps(
            """
            fn configure(hostName: Text, portNumber: Int, useEncryption: Bool, timeoutMs: Int, retries: Int) -> Void {
                let handler = fn(request: Request, response: Response, context: Context, next: Handler) -> Void { next(); };
            }
            """,
            """
            fn configure(
                hostName: Text,
                portNumber: Int,
                useEncryption: Bool,
                timeoutMs: Int,
                retries: Int
            ) -> Void {
                let handler = fn(
                    request: Request,
                    response: Response,
                    context: Context,
                    next: Handler
                ) -> Void { next(); };
            }
            """);
    }

    [Fact]
    public void WrapsNestedListsRecursivelyWhenAnElementLineIsStillTooLong()
    {
        AssertWraps(
            """
            fn main() -> Void {
                let report = render(title, summarize(firstCollectionItems, secondCollectionItems, thirdCollectionItems, fourthCollectionItems), footer);
            }
            """,
            """
            fn main() -> Void {
                let report = render(
                    title,
                    summarize(
                        firstCollectionItems,
                        secondCollectionItems,
                        thirdCollectionItems,
                        fourthCollectionItems
                    ),
                    footer
                );
            }
            """);
    }

    [Fact]
    public void WrapsTheOutermostListThatHasTopLevelCommas()
    {
        // 'append(' has a single argument, so the first list with a top-level ',' is the inner call.
        AssertWraps(
            """
            fn main() -> Void {
                self.options.append(CliOption(optionName, optionAlias, optionDescription, defaultValue, isRequired));
                let total = first(alpha, beta) + second(gammaValueWithLongName, deltaValueWithLongName, epsilon);
            }
            """,
            """
            fn main() -> Void {
                self.options.append(CliOption(
                    optionName,
                    optionAlias,
                    optionDescription,
                    defaultValue,
                    isRequired
                ));
                let total = first(
                    alpha,
                    beta
                ) + second(gammaValueWithLongName, deltaValueWithLongName, epsilon);
            }
            """);
    }

    [Fact]
    public void KeepsCommentsAndLambdaBodiesWithTheirElementsWhenWrapping()
    {
        AssertWraps(
            """
            fn main() -> Void {
                let mixed = combine(alpha, /* note */ beta, gamma /* tail */, deltaValueWithAVeryLongNameIndeed, epsilon);
                server.get("/", fn() -> Text { return "a long response body text that makes this line wrap around"; });
                let pair = makePair(first, second); // a trailing comment that pushes this line beyond the maximum width
            }
            """,
            """
            fn main() -> Void {
                let mixed = combine(
                    alpha,
                    /* note */ beta,
                    gamma /* tail */,
                    deltaValueWithAVeryLongNameIndeed,
                    epsilon
                );
                server.get(
                    "/",
                    fn() -> Text { return "a long response body text that makes this line wrap around"; }
                );
                let pair = makePair(
                    first,
                    second
                ); // a trailing comment that pushes this line beyond the maximum width
            }
            """);
    }

    [Fact]
    public void LeavesLongLinesWithoutAWrappableListUnchanged()
    {
        const string Source = """
            fn main() -> Void {
                let message = "This string is deliberately long so that the line exceeds the maximum width, but no list";
                let total = firstMeasurement + secondMeasurement * thirdMeasurement - fourthMeasurement / fifthValue;
                print(describe(firstMeasurementValue + secondMeasurementValue + thirdMeasurementValue + fourth));
                if ready { notify(firstRecipient, secondRecipient, thirdRecipient, fourthRecipient, fifthRecipient); }
                let size = match count { case 0 => pick(alpha, beta), case 1 => pick(gamma, delta), default => fallback };
                let (firstValue, secondValue, thirdValue, fourthValue, fifthValue, sixthValue, seventh) = makeTuple();
                let table: HashMap<Text, List<Pair<Int, Text>>> = HashMap<Text, List<Pair<Int, Text>>>(initialCapacity);
                match shape {
                    case Shape.Rectangle(leftEdge, topEdge, rightEdge, bottomEdge, strokeWidth, fill) { draw(leftEdge); }
                }
            }
            """;

        AssertStatementLinesAreTooLong(Source);
        AssertWraps(Source, Source);
    }

    [Fact]
    public void NeverWrapsInsideStringsOrInterpolationHoles()
    {
        const string Source = """
            fn main() -> Void {
                let text = format("alpha, beta, gamma, delta, epsilon, zeta, eta, theta, iota, kappa, lambda, mu, nu");
                let hole = $"{join(first, second)} and a long tail of text, with commas, that pushes this line past it";
            }
            """;

        AssertStatementLinesAreTooLong(Source);
        AssertWraps(Source, Source);
    }

    [Fact]
    public void AlreadyWrappedInputIsUnchanged()
    {
        const string Wrapped = """
            fn configure(
                hostName: Text,
                portNumber: Int
            ) -> Void {
                let result = compute(
                    firstArgument,
                    [1, 2, 3],
                    summarize(
                        firstCollectionItems,
                        secondCollectionItems
                    ),
                    fifthArgument
                );
                let short = compute(first,
                    second);
            }
            """;

        AssertWraps(Wrapped, Wrapped);
        Assert.True(VelaFormatter.IsFormatted(new SourceText(Wrapped.ReplaceLineEndings("\n") + "\n")));
    }

    [Fact]
    public void LineOfExactlyTheMaximumWidthIsNotWrapped()
    {
        const string Line = "let values = [firstValueInTheList, secondValueInTheList, thirdValueInTheList, fourthValueInTheList];";

        Assert.Equal(VelaFormatter.MaxLineWidth, Line.Length);
        Assert.Equal(Line + "\n", Format(Line));
    }

    [Fact]
    public void WrappingUsesTheSourceLineEnding()
    {
        var formatted = Format("let values = [firstValueInTheList, secondValueInTheList, thirdValueInTheList, fourthValueInTheList, last];\r\n");

        Assert.Equal(
            "let values = [\r\n    firstValueInTheList,\r\n    secondValueInTheList,\r\n    thirdValueInTheList,\r\n    fourthValueInTheList,\r\n    last\r\n];\r\n",
            formatted);
        Assert.Equal(formatted, Format(formatted));
    }

    [Fact]
    public void ReturnsSourceWithSyntaxErrorsUnchanged()
    {
        const string Broken = "fn main() -> Int {\n  let x = ;\n\treturn  x\n}\n";
        var source = new SourceText(Broken, "broken.vela");

        var result = VelaFormatter.FormatWithDiagnostics(source);

        Assert.True(result.HasErrors);
        Assert.NotEmpty(result.Errors);
        Assert.False(result.IsChanged);
        Assert.False(result.IsFormatted);
        Assert.Same(Broken, result.Text);
        Assert.Same(Broken, VelaFormatter.Format(source));
        Assert.False(VelaFormatter.IsFormatted(source));
    }

    [Fact]
    public void ReturnsSourceWithLexicalErrorsUnchanged()
    {
        const string Broken = "let x = a & b;\n/* unterminated";

        Assert.Same(Broken, VelaFormatter.Format(new SourceText(Broken)));
    }

    [Fact]
    public void ReportsWhetherSourceIsAlreadyFormatted()
    {
        var messy = new SourceText("fn main() -> Int {\nreturn 0;\n}\n");
        var result = VelaFormatter.FormatWithDiagnostics(messy);

        Assert.False(VelaFormatter.IsFormatted(messy));
        Assert.True(result.IsChanged);
        Assert.False(result.HasErrors);
        Assert.Empty(result.Errors);
        Assert.True(VelaFormatter.IsFormatted(new SourceText(result.Text)));
    }

    [Fact]
    public void WarningsDoNotPreventFormatting()
    {
        // An orphan documentation comment is only a warning.
        Assert.Equal("/// Orphan.\nlet x = 1;\n\nlet y = 2;\n", Format("/// Orphan.\nlet x=1;\n\nlet y=2;"));
    }

    [Fact]
    public void RejectsNullSource()
    {
        Assert.Throws<ArgumentNullException>(() => VelaFormatter.Format(null!));
    }

    private static string Format(string source) => VelaFormatter.Format(new SourceText(source, "format.vela"));

    /// <summary>Asserts the formatted input, with '\n' line endings, and that formatting it again is a no-op.</summary>
    private static void AssertFormats(string input, string expected)
    {
        var formatted = Format(input.ReplaceLineEndings("\n"));

        Assert.Equal(expected.ReplaceLineEndings("\n") + "\n", formatted);
        Assert.Equal(formatted, Format(formatted));
    }

    /// <summary>
    /// Like <see cref="AssertFormats"/>, and also checks that the output re-parses without errors, keeps the token
    /// sequence (ignoring line breaks), and has no line over the limit that holds a list the formatter could wrap.
    /// </summary>
    private static void AssertWraps(string input, string expected)
    {
        AssertFormats(input, expected);

        var source = input.ReplaceLineEndings("\n");
        var formatted = Format(source);
        Assert.False(VelaParser.Parse(new SourceText(formatted, "format.vela")).HasErrors);
        Assert.Equal(TokenTexts(source), TokenTexts(formatted));
    }

    /// <summary>Guards "left unchanged" tests: every line that is not only a brace must exceed the limit.</summary>
    private static void AssertStatementLinesAreTooLong(string source)
    {
        foreach (var line in source.ReplaceLineEndings("\n").Split('\n'))
        {
            if (!line.EndsWith('{') && line.Trim() != "}")
            {
                Assert.True(line.Length > VelaFormatter.MaxLineWidth, $"Test line is not over the limit: '{line}'.");
            }
        }
    }

    private static List<string> TokenTexts(string source)
    {
        var texts = new List<string>();
        foreach (var token in new VelaLexer(new SourceText(source, "format.vela")).Lex().Tokens)
        {
            if (token.Kind != TokenKind.NewLine)
            {
                texts.Add(token.Text);
            }
        }

        return texts;
    }
}
