using System.Collections.Immutable;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Vela.Backend;
using Vela.Core.Source;
using Vela.Runtime;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Compiles and runs Vela programs inside the test process, without building a project.</summary>
internal static partial class GeneratedProgram
{
    // The implicit usings of the project that the compiler creates for a program.
    private const string Usings = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;
        """;

    // A warning stops the build of a program, so it also has to stop a test.
    private static readonly CSharpCompilationOptions CSharpOptions = new(
        OutputKind.ConsoleApplication,
        optimizationLevel: OptimizationLevel.Release,
        allowUnsafe: true,
        generalDiagnosticOption: ReportDiagnostic.Error,
        nullableContextOptions: NullableContextOptions.Enable,
        specificDiagnosticOptions: VelaBuildService.AllowedWarnings.Split(';').Append("CS1701").Append("CS1702")
            .Select(static code => KeyValuePair.Create(code, ReportDiagnostic.Suppress)));

    private static readonly ImmutableArray<MetadataReference> References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(static path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(path) is "netstandard.dll" or "mscorlib.dll")
            .Append(typeof(VelaNumeric).Assembly.Location)
            .Select(static path => MetadataReference.CreateFromFile(path))
    ];

    // A program that starts replaces the redirected console of its process, which here is the one of all the tests.
    private const string ConsoleSetup = "VelaEnvironment.Initialize(args);";

    static GeneratedProgram() => ThreadOutput.Install();

    public static string Generate(string source, bool optimize)
    {
        var compilation = VelaCompiler.Compile(new SourceText(source, "program.vela"), new VelaCompileOptions { Optimize = optimize });
        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics
            .Where(static diagnostic => !diagnostic.Code.StartsWith("VELW", StringComparison.Ordinal))
            .Select(diagnostic => $"{diagnostic.Code} {new SourceText(source, "program.vela").GetLocation(diagnostic.Span)}: {diagnostic.Message}")));
        return compilation.GeneratedSource!;
    }

    /// <summary>Runs a program and returns what it writes to the console, with its exit code when it is not 0.</summary>
    public static string Run(string source, bool optimize) => Prepare(source, optimize)();

    /// <summary>Compiles a program and returns the function that runs it.</summary>
    public static Func<string> Prepare(string source, bool optimize) => PrepareGenerated(Generate(source, optimize));

    private static Func<string> PrepareGenerated(string generated)
    {
        Assert.Contains(ConsoleSetup, generated, StringComparison.Ordinal);
        generated = generated.Replace(ConsoleSetup, string.Empty, StringComparison.Ordinal);
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create(
            "Generated" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(Usings, options), CSharpSyntaxTree.ParseText(generated, options)],
            References,
            CSharpOptions);
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)) + Environment.NewLine + generated);
        var bytes = image.ToArray();
        return () => Execute(bytes);
    }

    private static string Execute(byte[] image)
    {
        var context = new AssemblyLoadContext(null, isCollectible: true);
        try
        {
            var main = context.LoadFromStream(new MemoryStream(image)).EntryPoint!;
            var output = ThreadOutput.Capture(() => (int)main.Invoke(null, [Array.Empty<string>()])!);

            // Two programs without output are equal, which would hide that nothing was compared.
            Assert.False(string.IsNullOrWhiteSpace(output), "The program wrote nothing.");
            return output;
        }
        finally
        {
            context.Unload();
        }
    }

    /// <summary>Checks that the optimizer changes neither the results nor the failures, and returns the output.</summary>
    public static string RunBothWays(string source)
    {
        var expected = Run(source, optimize: false);
        var generated = Generate(source, optimize: true);
        var actual = PrepareGenerated(generated)();
        Assert.Equal(expected, actual);

        // The versions of a loop race after more iterations than a test has. A forecast that does not get the length does not wait.
        var eager = ForecastLength().Replace(generated, "$1()$2");
        Assert.DoesNotContain(".Starts((", eager, StringComparison.Ordinal);
        if (eager != generated)
        {
            Assert.Equal(expected, PrepareGenerated(eager)());
        }

        return actual;
    }

    [GeneratedRegex(@"(__velaForecast\d+\.(?:Starts|Begin))\(.+\)(\)|;)(?=\r?$)", RegexOptions.Multiline)]
    private static partial Regex ForecastLength();
}

/// <summary>Gives each thread its own console output, so that several programs can run at the same time.</summary>
internal sealed class ThreadOutput(TextWriter console) : TextWriter
{
    private static readonly ThreadLocal<StringWriter?> _captured = new();

    public override Encoding Encoding => console.Encoding;

    private TextWriter Current => _captured.Value ?? console;

    public static void Install()
    {
        Console.SetOut(new ThreadOutput(Console.Out));
        Console.SetError(new ThreadOutput(Console.Error));
    }

    public static string Capture(Func<int> program)
    {
        using var writer = new StringWriter();
        _captured.Value = writer;
        try
        {
            if (program() is not 0 and var code)
            {
                writer.WriteLine($"exit code {code}");
            }
        }
        finally
        {
            _captured.Value = null;
        }

        return writer.ToString();
    }

    public override void Write(char value) => Current.Write(value);

    public override void Write(string? value) => Current.Write(value);

    public override void Write(char[] buffer, int index, int count) => Current.Write(buffer, index, count);

    public override void Write(ReadOnlySpan<char> buffer) => Current.Write(buffer);

    public override void WriteLine(string? value) => Current.WriteLine(value);
}
