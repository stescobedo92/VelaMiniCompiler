using System.Collections.Immutable;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Vela.Backend;
using Vela.Core.Source;
using Vela.Runtime;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Compiles and runs Vela programs inside the test process, without building a project.</summary>
internal static class GeneratedProgram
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

    private static readonly ImmutableArray<MetadataReference> References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(static path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(path) is "netstandard.dll" or "mscorlib.dll")
            .Append(typeof(VelaNumeric).Assembly.Location)
            .Select(static path => MetadataReference.CreateFromFile(path))
    ];

    private static readonly ThreadOutput Output = ThreadOutput.Install();

    public static string Generate(string source, bool optimize)
    {
        var compilation = VelaCompiler.Compile(new SourceText(source, "program.vela"), new VelaCompileOptions { Optimize = optimize });
        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics
            .Where(static diagnostic => !diagnostic.Code.StartsWith("VELW", StringComparison.Ordinal))
            .Select(diagnostic => $"{diagnostic.Code} {new SourceText(source, "program.vela").GetLocation(diagnostic.Span)}: {diagnostic.Message}")));
        return compilation.GeneratedSource!;
    }

    /// <summary>Runs a program and returns what it writes to the console.</summary>
    public static string Run(string source, bool optimize) => Prepare(source, optimize)();

    /// <summary>Compiles a program and returns the function that runs it.</summary>
    public static Func<string> Prepare(string source, bool optimize)
    {
        var generated = Generate(source, optimize);
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create(
            "Generated" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(Usings, options), CSharpSyntaxTree.ParseText(generated, options)],
            References,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication, optimizationLevel: OptimizationLevel.Release, allowUnsafe: true));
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
            return Output.Capture(() => main.Invoke(null, [Array.Empty<string>()]));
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
        var actual = Run(source, optimize: true);
        Assert.Equal(expected, actual);
        return actual;
    }
}

/// <summary>Gives each thread its own console output, so that several programs can run at the same time.</summary>
internal sealed class ThreadOutput(TextWriter console) : TextWriter
{
    private readonly ThreadLocal<StringWriter?> _captured = new();

    public override Encoding Encoding => console.Encoding;

    private TextWriter Current => _captured.Value ?? console;

    public static ThreadOutput Install()
    {
        var output = new ThreadOutput(Console.Out);
        Console.SetOut(output);
        return output;
    }

    public string Capture(Action action)
    {
        using var writer = new StringWriter();
        _captured.Value = writer;
        try
        {
            action();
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
