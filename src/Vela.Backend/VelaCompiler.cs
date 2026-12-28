using Vela.Core.Diagnostics;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>Compiles Vela source into deterministic C# source code.</summary>
public static class VelaCompiler
{
    public static VelaCompilation Compile(SourceText source)
        => Compile(source, []);

    /// <summary>Compiles one Vela source document with explicit compiler options.</summary>
    public static VelaCompilation Compile(SourceText source, VelaCompileOptions options)
        => Compile(source, [], options);

    /// <summary>Compiles Vela source while binding the supplied locked native package manifests.</summary>
    public static VelaCompilation Compile(SourceText source, IReadOnlyList<VelaLibraryImport> imports, VelaCompileOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(imports);

        return CompileCore(source, imports, new HashSet<string>(StringComparer.Ordinal), null, options ?? VelaCompileOptions.Default);
    }

    /// <summary>Compiles dependency-ordered Vela source libraries together with an application source document.</summary>
    public static VelaCompilation Compile(
        IReadOnlyList<VelaSourceDocument> documents,
        IReadOnlyList<VelaLibraryImport>? imports = null,
        VelaCompileOptions? options = null)
    {
        var bundle = VelaSourceBundle.Create(documents);
        return CompileCore(bundle.CombinedSource, imports ?? [], bundle.SourcePackages, bundle, options ?? VelaCompileOptions.Default);
    }

    private static VelaCompilation CompileCore(
        SourceText source,
        IReadOnlyList<VelaLibraryImport> imports,
        IReadOnlySet<string> sourcePackages,
        VelaSourceBundle? sourceBundle,
        VelaCompileOptions options)
    {

        var parseResult = sourceBundle?.Parse(options.SyntaxCache) ?? VelaParser.Parse(source);
        var diagnostics = new DiagnosticBag();
        diagnostics.AddRange(parseResult.Diagnostics);
        if (diagnostics.HasErrors)
        {
            return new VelaCompilation(source, parseResult, diagnostics.Items.ToArray(), null, sourceBundle);
        }

        var emitter = new CSharpEmitter(
            source,
            diagnostics,
            imports,
            sourcePackages,
            sourceBundle is null ? null : sourceBundle.GetLocation,
            sourceBundle is null && options.SyntaxCache is not null ? options with { SyntaxCache = null } : options,
            sourceBundle is null ? null : sourceBundle.GetPackage)
        {
            TestScopeStart = sourceBundle?.ApplicationStart ?? 0
        };
        var generatedSource = DeepSyntax.Run(parseResult.Root, () => emitter.Emit(parseResult.Root));
        return new VelaCompilation(
            source,
            parseResult,
            diagnostics.Items.ToArray(),
            diagnostics.HasErrors ? null : generatedSource,
            sourceBundle,
            emitter.RequiresGui,
            emitter.RequiresHttp,
            emitter.RequiresGrpc,
            emitter.RequiresSqlite,
            emitter.RequiresPostgres,
            emitter.SemanticModel)
        {
            NuGet = options.NuGet,
            RequiresDuckDb = emitter.RequiresDuckDb,
            RequiresYaml = emitter.RequiresYaml,
            RequiresApp = emitter.RequiresApp,

            // The portable back ends bind the program again when this is null.
            Intermediate = emitter.Intermediate is { IsRecording: true } intermediate ? intermediate : null
        };
    }

    /// <summary>Compiles one Vela library source document and records its native FFI exports.</summary>
    public static VelaLibraryCompilation CompileLibrary(SourceText source, string packageName, VelaCompileOptions? options = null)
        => CompileLibraryCore(source, packageName, null, options);

    /// <summary>Compiles all units in a native package and retains their source locations.</summary>
    public static VelaLibraryCompilation CompileLibrary(IReadOnlyList<VelaSourceDocument> documents, string packageName, VelaCompileOptions? options = null)
    {
        var bundle = VelaSourceBundle.Create(documents);
        return CompileLibraryCore(bundle.CombinedSource, packageName, bundle, options);
    }

    private static VelaLibraryCompilation CompileLibraryCore(SourceText source, string packageName, VelaSourceBundle? bundle, VelaCompileOptions? options)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageName);

        var parseResult = bundle?.Parse(null) ?? VelaParser.Parse(source);
        var diagnostics = new DiagnosticBag();
        diagnostics.AddRange(parseResult.Diagnostics);
        if (diagnostics.HasErrors)
        {
            var compilation = new VelaCompilation(source, parseResult, diagnostics.Items.ToArray(), null, bundle);
            return new VelaLibraryCompilation(compilation, []);
        }

        var emitter = new CSharpEmitter(source, diagnostics, getLocation: bundle is null ? null : bundle.GetLocation, options: options, getPackage: bundle is null ? null : bundle.GetPackage);
        var emission = DeepSyntax.Run(parseResult.Root, () => emitter.EmitLibrary(parseResult.Root, packageName));
        var result = new VelaCompilation(
            source,
            parseResult,
            diagnostics.Items.ToArray(),
            diagnostics.HasErrors ? null : emission.GeneratedSource, bundle) { Intermediate = emitter.Intermediate };
        return new VelaLibraryCompilation(result, diagnostics.HasErrors ? [] : emission.Exports);
    }
}

/// <summary>Contains the compilation and ABI export surface of a Vela library source file.</summary>
public sealed record VelaLibraryCompilation(VelaCompilation Compilation, IReadOnlyList<VelaFfiExport> Exports);
