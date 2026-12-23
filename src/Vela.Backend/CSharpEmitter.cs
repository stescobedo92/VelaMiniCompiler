using System.Globalization;
using System.Text;
using Vela.Backend.Emission;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>Performs Vela semantic checks while emitting deterministic, Native AOT-safe C#.</summary>
internal sealed partial class CSharpEmitter
{
    private static readonly string[] OptionMatchVariants = ["Some", "None"];
    private static readonly string[] ResultMatchVariants = ["Ok", "Err"];
    private static readonly CoreParameter[] SystemExecParameters =
    [
        new("program", VelaType.Text),
        new("args", new VelaType("List", [VelaType.Text])),
        new("timeout_ms", VelaType.Int, "30000"),
        new("max_output_bytes", VelaType.Int, "1048576")
    ];
    private static readonly HashSet<string> CSharpKeywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
        "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed",
        "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace",
        "new", "null", "object", "operator", "out", "override", "params", "private", "protected", "public", "readonly", "ref", "return",
        "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try",
        "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while"
    };
    private static readonly HashSet<string> CoreModules = new(StringComparer.Ordinal)
    {
        "vela.core.json", "vela.core.crypto", "vela.core.tcp", "vela.core.text", "vela.core.math",
        "vela.core.time", "vela.core.random", "vela.core.io", "vela.core.encoding", "vela.core.env",
        "vela.core.system", "vela.core.console", "vela.core.gui", "vela.core.http", "vela.core.di",
        "vela.core.graphql", "vela.core.grpc", "vela.core.app", "vela.core.sqlite", "vela.core.postgres",
        "vela.core.uuid", "vela.core.date", "vela.core.bytes", "vela.core.stream", "vela.core.ownership", "vela.core.simd",
        "vela.core.regex", "vela.core.xml", "vela.core.yaml", "vela.core.duckdb", "vela.core.nuget", "vela.concurrent"
    };
    private static readonly Dictionary<string, int> RuntimeExceptionRanks = new(StringComparer.Ordinal)
    {
        ["VelaRuntimeException"] = 0,
        ["VelaIoException"] = 1,
        ["VelaNetworkException"] = 1,
        ["VelaFormatException"] = 1,
        ["VelaOverflowException"] = 1,
        ["VelaArithmeticException"] = 1,
        ["VelaNullReferenceException"] = 1,
        ["VelaIndexOutOfRangeException"] = 1,
        ["VelaKeyNotFoundException"] = 1,
        ["VelaInvalidCastException"] = 1,
        ["VelaCancellationException"] = 1,
        ["VelaCleanupException"] = 1,
        ["VelaProcessException"] = 1
    };

    private readonly DiagnosticBag _diagnostics;
    private readonly SourceText _source;
    private readonly VelaCompileOptions _options;

    // Null unless tooling asked for it: every recording site is a null-conditional call on existing objects.
    private readonly VelaSemanticModel? _semantic;

    // The function, method, or script body whose locals are being declared (for editor completion).
    private TextSpan? _bindingScope;
    private CodeWriter _writer = new();

    // Type parameters in scope for the declaration being emitted, with their constraints.
    private Dictionary<string, GenericConstraint> _genericContext = new(StringComparer.Ordinal);
    private readonly Dictionary<IReadOnlyList<GenericParameterSyntax>, Dictionary<string, GenericConstraint>> _constraintCache = new(ReferenceEqualityComparer.Instance);
    private readonly VelaModuleIndex _modules;
    private readonly Dictionary<string, FunctionSymbol> _functions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RecordSymbol> _records = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ObjectSymbol> _objects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EnumSymbol> _enums = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ConstantSymbol> _constants = new(StringComparer.Ordinal);
    private readonly Dictionary<string, VelaLibraryImport> _imports;
    private readonly Dictionary<string, VelaLibraryImport> _importsByAlias = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _coreModuleAliases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _sourcePackageAliases = new(StringComparer.Ordinal);
    private readonly IReadOnlySet<string> _sourcePackages;
    private readonly Func<TextSpan, TextLocation> _getLocation;
    private readonly Func<TextSpan, string?>? _getPackage;
    private ObjectSymbol? _currentObject;
    private string? _currentRecord;
    private string? CurrentOwner => _currentRecord ?? _currentObject?.Key;
    private bool _libraryMode;
    private string _libraryPackageName = string.Empty;
    private readonly List<VelaFfiExport> _ffiExports = [];
    private readonly Stack<string> _deferScopes = new();
    private int _loopDepth;
    private int _switchIdentifier;
    private int _deferScopeIdentifier;
    private int _deferSnapshotIdentifier;
    private int _runtimeExceptionMemberIdentifier;
    private int _destructuringIdentifier;
    private int _callArgumentIdentifier;
    private int _compoundIdentifier;
    private int _rangeIdentifier;
    private int _armIdentifier;
    private bool _isEmittingAsyncFunction;

    // The file named by the last line directive of the declaration being emitted.
    private string? _lineFile;

    // Null unless this compilation can reuse bodies. See CSharpEmitter.Reuse.cs.
    private DeclarationFingerprints? _fingerprints;

    // Counts what a body does beyond its own text and the declarations it names, such as registering a JSON contract
    // or searching all records for a table. Bodies that change it are emitted every time.
    private int _sharedUses;

    // Lets an expression know whether something inside it waits.
    private int _awaits;

    /// <summary>Gets the collected declarations and references, when requested through the compile options.</summary>
    internal VelaIntermediate Intermediate { get; private set; } = null!;

    public VelaSemanticModel? SemanticModel => _semantic;

    /// <summary>Gets whether the compiled program imports the desktop GUI module.</summary>
    public bool RequiresGui { get; private set; }

    /// <summary>Gets whether the compiled program imports HTTP and/or GraphQL modules.</summary>
    public bool RequiresHttp { get; private set; }

    /// <summary>Gets whether the compiled program imports the gRPC module.</summary>
    public bool RequiresGrpc { get; private set; }

    /// <summary>Gets whether the compiled program imports the SQLite module.</summary>
    public bool RequiresSqlite { get; private set; }

    /// <summary>Gets whether the compiled program imports the PostgreSQL module.</summary>
    public bool RequiresPostgres { get; private set; }
    public bool RequiresDuckDb { get; private set; }
    public bool RequiresYaml { get; private set; }

    /// <summary>Gets whether the program describes an application for the web, Android or the desktop.</summary>
    public bool RequiresApp { get; private set; }

    public CSharpEmitter(
        SourceText source,
        DiagnosticBag diagnostics,
        IReadOnlyList<VelaLibraryImport>? imports = null,
        IReadOnlySet<string>? sourcePackages = null,
        Func<TextSpan, TextLocation>? getLocation = null,
        VelaCompileOptions? options = null,
        Func<TextSpan, string?>? getPackage = null)
    {
        _diagnostics = diagnostics;
        _source = source;
        _options = options ?? VelaCompileOptions.Default;

        // Instrumented programs report every statement, so their statements stay separate.
        _optimize = _options.Optimize && !_options.Coverage && !_options.DebugHooks;
        _semantic = _options.CollectSemanticModel ? new VelaSemanticModel() : null;
        _imports = (imports ?? []).ToDictionary(static importItem => importItem.PackageName, StringComparer.Ordinal);
        _sourcePackages = sourcePackages ?? new HashSet<string>(StringComparer.Ordinal);
        _getLocation = getLocation ?? source.GetLocation;
        _getPackage = getPackage;
        _modules = new VelaModuleIndex(_getLocation, getPackage, diagnostics, static name => VelaType.IsBuiltIn(name) || RuntimeExceptionRanks.ContainsKey(name), IsHostType);
    }

    public string Emit(CompilationUnitSyntax root)
    {
        _libraryMode = false;
        _libraryPackageName = string.Empty;
        return EmitCore(root);
    }

    public VelaLibraryEmission EmitLibrary(CompilationUnitSyntax root, string packageName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageName);
        _libraryMode = true;
        _libraryPackageName = packageName;
        var source = EmitCore(root);
        return new VelaLibraryEmission(source, _ffiExports.ToArray());
    }

    private string EmitCore(CompilationUnitSyntax root)
    {
        Intermediate = new VelaIntermediate(root);
        _modules.Bind(root);
        RegisterDeclarations(root);
        RegisterImports(root);
        DeclareTopLevelSymbols(root);

        // Evaluate every constant up front so unused ones are still checked.
        foreach (var constant in _constants.Values)
        {
            _ = EvaluateConstant(constant);
        }

        PrepareReuse(root);
        _writer.WriteLine("// <auto-generated />");
        for (var index = 0; index < _options.NuGet.Count; index++)
        {
            _writer.WriteLine($"extern alias VelaPackage{index};");
        }

        _writer.WriteLine("using System;");
        _writer.WriteLine("using System.Collections.Generic;");
        _writer.WriteLine("using System.Runtime.InteropServices;");
        _writer.WriteLine("using System.Text;");
        _writer.WriteLine("using System.Threading.Tasks;");
        _writer.WriteLine("using Vela.Runtime;");
        if (_libraryMode || _importsByAlias.Values.Any(static importItem =>
                importItem.Manifest.AbiVersion >= 2
                || importItem.Manifest.Exports.Any(static exportItem =>
                    exportItem.ReturnType is "Text" or "Decimal"
                    || exportItem.Parameters.Contains("Text")
                    || exportItem.Parameters.Contains("Decimal"))))
        {
            _writer.WriteLine("using Vela.Runtime.Interop;");
        }

        if (RequiresGui)
        {
            _writer.WriteLine("using Vela.Ui;");
        }

        if (RequiresHttp)
        {
            _writer.WriteLine("using Vela.Http;");
        }

        if (RequiresGrpc)
        {
            _writer.WriteLine("using Vela.Grpc;");
        }

        if (RequiresSqlite)
        {
            _writer.WriteLine("using Vela.Sqlite;");
        }

        if (RequiresPostgres)
        {
            _writer.WriteLine("using Vela.Postgres;");
        }

        _writer.WriteLine();
        if (_importsByAlias.Count != 0)
        {
            _writer.WriteLine("[assembly: global::System.Runtime.CompilerServices.DisableRuntimeMarshalling]");
        }

        _writer.WriteLine("namespace Vela.Generated;");
        _writer.WriteLine();

        foreach (var declaration in root.Members.OfType<EnumDeclarationSyntax>())
        {
            EmitEnum(declaration);
            _writer.WriteLine();
        }

        foreach (var record in root.Members.OfType<RecordDeclarationSyntax>())
        {
            EmitRecord(record);
            _writer.WriteLine();
        }

        foreach (var declaration in root.Members.OfType<ObjectDeclarationSyntax>())
        {
            EmitObject(declaration);
            _writer.WriteLine();
        }

        if (_importsByAlias.Count > 0)
        {
            EmitImportedBindings();
            _writer.WriteLine();
        }

        _writer.WriteLine("public static class Program");
        _writer.WriteLine("{");
        _writer.Indent();
        if (!_libraryMode)
        {
            EmitEntryPoint(root);
        }

        foreach (var function in root.Members.OfType<FunctionDeclarationSyntax>())
        {
            _writer.WriteLine();
            EmitFunction(function);
        }

        if (Intermediate.Script.Operations.Length > 0)
        {
            _writer.WriteLine();
            EmitScript(Intermediate.Script);
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        if (_libraryMode)
        {
            _writer.WriteLine();
            EmitNativeExports(root);
        }

        _writer.WriteLine("#line default");
        EmitJsonContext();
        EmitGraphqlTypes();
        EmitGrpcTypes();
        // Resolve actual call targets before propagating loan requirements across functions and modules.
        new StreamLoans(Intermediate, _coreModuleAliases, _diagnostics).Check(root);
        new ValueLoans(Intermediate, _coreModuleAliases, _modules, _diagnostics).Check(root);
        _semantic?.Freeze();
        return _writer.ToString();
    }


    private void RegisterDeclarations(CompilationUnitSyntax root)
    {
        foreach (var member in root.Members)
        {
            switch (member)
            {
                case FunctionDeclarationSyntax function:
                    AddDeclaration(_functions, _modules.FunctionKey(function.Identifier), new FunctionSymbol(function), function.Identifier, "function");
                    break;
                case RecordDeclarationSyntax record:
                    AddType(_records, new RecordSymbol(record, _modules.TypeKey(record.Identifier), _modules.DisplayName(record.Identifier)), record.Identifier, "record");
                    break;
                case ObjectDeclarationSyntax declaration:
                    AddType(_objects, new ObjectSymbol(declaration, _modules.TypeKey(declaration.Identifier), _modules.DisplayName(declaration.Identifier)), declaration.Identifier, declaration.Kind.ToString().ToLowerInvariant());
                    break;
                case EnumDeclarationSyntax declaration:
                    AddType(_enums, new EnumSymbol(declaration, _modules.TypeKey(declaration.Identifier), _modules.DisplayName(declaration.Identifier)), declaration.Identifier, "enum");
                    break;
                case ConstStatementSyntax constant:
                    AddDeclaration(_constants, _modules.ConstantKey(constant.Identifier), new ConstantSymbol(constant), constant.Identifier, "constant");
                    break;
            }
        }
    }

    private void RegisterImports(CompilationUnitSyntax root)
    {
        foreach (var include in root.Members.OfType<IncludeDirectiveSyntax>())
        {
            if (_modules.Handles(include) || string.Equals(include.PackageName, "vela.core", StringComparison.Ordinal))
            {
                continue;
            }

            // A dependency with the name of a core module must not replace it.
            if (_sourcePackages.Contains(include.PackageName) && !CoreModules.Contains(include.PackageName))
            {
                var sourceAlias = include.Alias?.Text ?? include.PackageSegments[^1].Text;
                if (_sourcePackageAliases.TryGetValue(sourceAlias, out var existingSourcePackage))
                {
                    if (!string.Equals(existingSourcePackage, include.PackageName, StringComparison.Ordinal))
                    {
                        Report("VEL3000", include.Span, $"Duplicate package alias '{sourceAlias}'.", "Use a unique alias after 'as'.");
                    }

                    continue;
                }

                if (_importsByAlias.ContainsKey(sourceAlias) || _coreModuleAliases.ContainsKey(sourceAlias))
                {
                    Report("VEL3000", include.Span, $"Duplicate package alias '{sourceAlias}'.", "Use a unique alias after 'as'.");
                    continue;
                }

                _sourcePackageAliases.Add(sourceAlias, include.PackageName);
                continue;
            }

            if (include.PackageName.StartsWith("vela.core.", StringComparison.Ordinal) || string.Equals(include.PackageName, "vela.concurrent", StringComparison.Ordinal))
            {
                if (!CoreModules.Contains(include.PackageName))
                {
                    Report("VEL3014", include.Span, $"Unknown Vela core module '{include.PackageName}'.", "Import one of the documented vela.core modules.");
                    continue;
                }

                if (string.Equals(include.PackageName, "vela.core.gui", StringComparison.Ordinal))
                {
                    RequiresGui = true;
                }

                if (string.Equals(include.PackageName, "vela.core.http", StringComparison.Ordinal)
                    || string.Equals(include.PackageName, "vela.core.graphql", StringComparison.Ordinal))
                {
                    RequiresHttp = true;
                }

                if (string.Equals(include.PackageName, "vela.core.grpc", StringComparison.Ordinal))
                {
                    RequiresGrpc = true;
                }

                if (string.Equals(include.PackageName, "vela.core.sqlite", StringComparison.Ordinal))
                {
                    RequiresSqlite = true;
                }

                if (string.Equals(include.PackageName, "vela.core.postgres", StringComparison.Ordinal))
                {
                    RequiresPostgres = true;
                }

                RequiresDuckDb |= include.PackageName == "vela.core.duckdb";
                RequiresYaml |= include.PackageName == "vela.core.yaml";
                RequiresApp |= include.PackageName == "vela.core.app";
                var coreAlias = include.Alias?.Text ?? include.PackageSegments[^1].Text;
                if (_coreModuleAliases.TryGetValue(coreAlias, out var existingCoreModule))
                {
                    if (!string.Equals(existingCoreModule, include.PackageName, StringComparison.Ordinal))
                    {
                        Report("VEL3000", include.Span, $"Duplicate package alias '{coreAlias}'.", "Use a unique alias after 'as'.");
                    }

                    continue;
                }

                if (!_coreModuleAliases.TryAdd(coreAlias, include.PackageName) || _importsByAlias.ContainsKey(coreAlias) || _sourcePackageAliases.ContainsKey(coreAlias))
                {
                    Report("VEL3000", include.Span, $"Duplicate package alias '{coreAlias}'.", "Use a unique alias after 'as'.");
                }

                continue;
            }

            if (!_imports.TryGetValue(include.PackageName, out var importItem))
            {
                Report("VEL3014", include.Span, $"Package '{include.PackageName}' is not declared by the current build.", "Declare it in vela.toml and build the locked dependency graph.");
                continue;
            }

            var alias = include.Alias?.Text ?? include.PackageSegments[^1].Text;
            if (!_importsByAlias.TryAdd(alias, importItem) || _coreModuleAliases.ContainsKey(alias))
            {
                Report("VEL3000", include.Span, $"Duplicate package alias '{alias}'.", "Use a unique alias after 'as'.");
            }
        }
    }


    private void AddType<TSymbol>(Dictionary<string, TSymbol> symbols, TSymbol symbol, SyntaxToken identifier, string kind)
        where TSymbol : TypeSymbol => AddDeclaration(symbols, symbol.Key, symbol, identifier, kind);

    private void AddDeclaration<TSymbol>(Dictionary<string, TSymbol> symbols, string key, TSymbol symbol, SyntaxToken identifier, string kind)
    {
        if (!symbols.TryAdd(key, symbol))
        {
            Report("VEL3000", identifier.Span, $"Duplicate {kind} declaration '{identifier.Text}'.", "Rename one declaration so every symbol in this scope is unique.");
        }
    }

    /// <summary>
    /// Gets or sets the offset where the application document starts in a source bundle. <c>vela test</c> runs only
    /// the tests declared from here on, not those of source dependencies.
    /// </summary>
    internal int TestScopeStart { get; init; }

    private static bool IsTestFunction(FunctionDeclarationSyntax function)
    {
        foreach (var attribute in function.Attributes ?? [])
        {
            if (string.Equals(attribute.Name.Text, "test", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A test takes no parameters and returns Void; it passes when it returns and fails when it throws.</summary>
    private void ValidateTestFunction(FunctionDeclarationSyntax function)
    {
        if (function.Parameters.Count != 0 || function.GenericParameters.Count != 0)
        {
            Report("VEL3038", function.Identifier.Span, $"Test function '{function.Identifier.Text}' cannot declare parameters or generic parameters.", "Build the inputs inside the test.");
        }

        if (function.ReturnType is not (null or NamedTypeSyntax { Qualifier: null, Identifier.Text: "Void", TypeArguments.Count: 0 }))
        {
            Report("VEL3038", function.ReturnType.Span, $"Test function '{function.Identifier.Text}' must return Void.", "Signal failure with 'assert' instead of a return value.");
        }

        if (string.Equals(function.Identifier.Text, "main", StringComparison.Ordinal))
        {
            Report("VEL3038", function.Identifier.Span, "The entry function 'main' cannot be a test.", "Move the checks into a separate '@test' function.");
        }
    }

    /// <summary>
    /// In test mode the entry point runs the application's <c>@test</c> functions in declaration order instead of
    /// <c>main</c> or the top-level script. Each case is a static lambda, so the table allocates no closures.
    /// </summary>
    private void EmitTestEntryPoint(CompilationUnitSyntax root)
    {
        if (RequiresGui)
        {
            _writer.WriteLine("[System.STAThread]");
        }

        _writer.WriteLine("public static int Main(string[] args)");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine("VelaEnvironment.Initialize(args);");
        _writer.WriteLine("VelaTestCase[] tests =");
        _writer.WriteLine("[");
        _writer.Indent();
        var count = 0;
        foreach (var member in root.Members)
        {
            if (member is not FunctionDeclarationSyntax function || !IsTestFunction(function) || function.Span.Start < TestScopeStart)
            {
                continue;
            }

            var name = EscapeIdentifier(_modules.FunctionKey(function.Identifier));
            var invocation = function.AsyncKeyword is null ? $"{name}()" : $"{name}().GetAwaiter().GetResult()";
            if (RequiresApp)
            {
                invocation = $"{{ {AppNamespace}VelaApp.BeginTest(); {invocation}; }}";
            }

            _writer.WriteLine($"new VelaTestCase({QuoteString(function.Identifier.Text)}, {SourceLocationCode(function.Identifier.Span)}, static () => {invocation}),");
            count++;
        }

        _writer.Unindent();
        _writer.WriteLine("];");
        _writer.WriteLine("return VelaTestRunner.Run(args, tests);");
        _writer.Unindent();
        _writer.WriteLine("}");
        if (count == 0)
        {
            _diagnostics.ReportWarning("VELW007", root.EndOfFileToken.Span, "No '@test' functions were found.", "Mark test functions with '@test'.");
        }
    }

    private void EmitEntryPoint(CompilationUnitSyntax root)
    {
        BeginDeclaration();
        if (_options.TestMode)
        {
            EmitTestEntryPoint(root);
            return;
        }

        if (RequiresGui || RequiresApp)
        {
            _writer.WriteLine("[System.STAThread]");
        }

        _writer.WriteLine("public static int Main(string[] args)");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine("VelaEnvironment.Initialize(args);");

        if (_functions.TryGetValue("main", out var main))
        {
            if (main.Syntax.Parameters.Count != 0)
            {
                Report("VEL3006", main.Syntax.Identifier.Span, "The entry function 'main' cannot declare parameters.", "Declare 'fn main() -> Int:' without parameters.");
            }

            if (main.GenericNames.Length != 0)
            {
                Report("VEL3006", main.Syntax.Identifier.Span, "The entry function 'main' cannot declare generic parameters.", "Declare a non-generic 'fn main() -> Int:'.");
            }

            var returnType = ResolveType(main.Syntax.ReturnType, main.GenericNames, main.Syntax.Identifier.Span, defaultType: VelaType.WholeNumber, allowVoid: true);
            if (!returnType.IsSameAs(VelaType.WholeNumber) && !returnType.IsSameAs(VelaType.Unit))
            {
                Report("VEL3020", main.Syntax.Identifier.Span, "The entry function 'main' must return Int or Void.", "Change the declaration to 'fn main() -> Int { ... }' or 'fn main() -> Void { ... }'.");
            }

            var invocation = main.Syntax.AsyncKeyword is null ? "main()" : "main().GetAwaiter().GetResult()";
            if (returnType.IsSameAs(VelaType.Unit))
            {
                _writer.WriteLine($"{invocation};");
                _writer.WriteLine("return 0;");
            }
            else
            {
                _writer.WriteLine($"return checked((int){invocation});");
            }
        }
        else if (root.Members.Any(static member => member is not FunctionDeclarationSyntax and not RecordDeclarationSyntax and not ObjectDeclarationSyntax and not EnumDeclarationSyntax and not IncludeDirectiveSyntax and not ConstStatementSyntax))
        {
            _writer.WriteLine("return __script();");
        }
        else
        {
            _writer.WriteLine("return 0;");
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }



    private ExpressionResult EmitExpression(ExpressionSyntax expression, Scope scope)
    {
        var op = Intermediate.Instruction(expression);
        var result = op.Opcode switch
        {
            MirOpcode.Literal => EmitLiteral((LiteralExpressionSyntax)op.Source),
            MirOpcode.Read => EmitName((NameExpressionSyntax)op.Source, scope),
            MirOpcode.Member => EmitMember((MemberAccessExpressionSyntax)op.Source, scope),
            MirOpcode.Index => EmitIndex((IndexExpressionSyntax)op.Source, scope),
            MirOpcode.Unary => EmitUnary((UnaryExpressionSyntax)op.Source, scope),
            MirOpcode.Await => EmitAwait((AwaitExpressionSyntax)op.Source, scope),
            MirOpcode.Binary or MirOpcode.AndThen or MirOpcode.OrElse => EmitBinary(op, scope),
            MirOpcode.Store => EmitAssignment((AssignmentExpressionSyntax)op.Source, scope),
            MirOpcode.Group => EmitParenthesized((ParenthesizedExpressionSyntax)op.Source, scope),
            MirOpcode.Tuple => EmitTuple((TupleExpressionSyntax)op.Source, scope),
            MirOpcode.Call => EmitCall((CallExpressionSyntax)op.Source, scope),
            MirOpcode.List => EmitList((ListExpressionSyntax)op.Source, scope),
            MirOpcode.Closure => EmitLambda((LambdaExpressionSyntax)op.Source, scope),
            MirOpcode.Range => ReportRangeOutsideFor((RangeExpressionSyntax)op.Source),
            MirOpcode.Interpolate => EmitInterpolatedString((InterpolatedStringExpressionSyntax)op.Source, scope),
            MirOpcode.Match => EmitMatchExpression((MatchExpressionSyntax)op.Source, scope),
            MirOpcode.Select => EmitIfExpression(op, scope),
            MirOpcode.With => EmitWith((WithExpressionSyntax)op.Source, scope),
            _ => UnsupportedExpression(expression)
        };
        op.Type = result.Type;
        return result;
    }

    /// <summary>Emits a copy of a record in which some fields change. The values are read in the order of the source.</summary>
    private ExpressionResult EmitWith(WithExpressionSyntax copy, Scope scope)
    {
        var receiver = EmitExpression(copy.Receiver, scope);
        var values = copy.Fields.Select(field => EmitExpression(field.Expression, scope)).ToArray();
        if (!_records.TryGetValue(receiver.Type.Name, out var record))
        {
            if (!receiver.Type.IsUnknown)
            {
                Report("VEL3002", copy.WithKeyword.Span, $"'with' copies a record, but received '{receiver.Type}'.", "Change the fields of a class or a struct with an assignment.");
            }

            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var substitutions = CreateGenericSubstitutions(record.GenericNames, receiver.Type.TypeArguments.ToArray());
        var names = new HashSet<string>(StringComparer.Ordinal);
        var changes = new List<string>(values.Length);
        foreach (var (index, change) in copy.Fields.Index())
        {
            var name = change.Name!;
            if (record.Syntax.Members.OfType<RecordFieldSyntax>().FirstOrDefault(candidate => candidate.Identifier.Text == name.Text) is not { } field)
            {
                Report("VEL3009", name.Span, $"Record '{record.DisplayName}' has no field '{name.Text}'.", "Use the name of a declared field.");
                continue;
            }

            if (!names.Add(name.Text))
            {
                Report("VEL3000", name.Span, $"The field '{name.Text}' changes more than once.", "Write each field only once.");
                continue;
            }

            _modules.CheckMember(name, field.Visibility, receiver.Type, CurrentOwner);
            ReferenceMember(name, record.Key);
            ReportAttributeUse(field.Attributes ?? [], name.Span, $"field '{record.DisplayName}.{name.Text}'");
            var type = ResolveType(field.Type, record.GenericNames, field.Type.Span).Substitute(substitutions);
            EnsureAssignable(type, values[index].Type, change.Expression.Span);
            changes.Add($"{EscapeIdentifier(name.Text)} = {CoerceCode(type, values[index], change.Expression)}");
        }

        return new ExpressionResult(receiver.Type, $"({receiver.Code} with {{ {string.Join(", ", changes)} }})");
    }

    private ExpressionResult EmitLambda(LambdaExpressionSyntax lambda, Scope scope)
    {
        var parameterTypes = new List<VelaType>();
        var parameterNames = new List<string>();
        var lambdaScope = new Scope(scope);
        foreach (var parameter in lambda.Parameters)
        {
            var parameterType = ResolveType(parameter.Type, CurrentGenericNames, parameter.Type.Span);
            parameterTypes.Add(parameterType);
            parameterNames.Add(AddVariable(
                lambdaScope,
                parameter.Identifier.Text,
                new VariableSymbol(parameterType, false),
                parameter.Identifier.Span,
                BindingKind.Parameter,
                visibleIn: lambda.Span));
        }

        var returnType = ResolveType(lambda.ReturnType, CurrentGenericNames, lambda.ReturnType.Span, allowVoid: true);
        var functionType = CreateFunctionType(parameterTypes.ToArray(), returnType);
        if (!VelaCallbackEmitter.IsSupportedSignature(functionType))
        {
            Report(
                "VEL3030",
                lambda.Span,
                $"Lambdas accept at most {VelaCallbackEmitter.MaximumParameters} parameters, none of type Void.",
                "Group the values in a record or split the work into a named function.");
        }

        // The body is emitted into its own writer and inlined as a C# lambda expression: the C# compiler caches
        // lambdas that capture nothing, so they allocate a delegate once instead of on every evaluation.
        var previousAsync = _isEmittingAsyncFunction;
        var previousLoopDepth = _loopDepth;
        var outerWriter = _writer;
        _isEmittingAsyncFunction = false;
        _loopDepth = 0;
        _writer = new CodeWriter();
        _writer.Indent();
        string body;
        try
        {
            var alwaysReturns = EmitBlock(lambda.Body, lambdaScope, returnType, isTailBlock: true);
            if (!alwaysReturns && returnType.IsSameAs(VelaType.Unit))
            {
                _writer.WriteLine("return;");
            }
            else if (!alwaysReturns)
            {
                Report("VEL3007", lambda.Span, $"Lambda does not return {returnType} on every path.", "Return a value from every path.");
                _writer.WriteLine($"return {DefaultValue(returnType)};");
            }

            body = _writer.ToString();
        }
        finally
        {
            _writer = outerWriter;
            _isEmittingAsyncFunction = previousAsync;
            _loopDepth = previousLoopDepth;
        }

        var parameterList = string.Join(
            ", ",
            parameterNames.Select((name, index) => $"{CSharpType(parameterTypes[index])} {name}"));
        var delegateType = VelaCallbackEmitter.CSharpDelegateType(functionType, CSharpType);
        return new ExpressionResult(functionType, $"(({delegateType})(({parameterList}) =>{Environment.NewLine}{{{Environment.NewLine}{body}}}))");
    }

    private static VelaType CreateFunctionType(VelaType[] parameterTypes, VelaType returnType)
    {
        var arguments = new VelaType[parameterTypes.Length + 1];
        for (var index = 0; index < parameterTypes.Length; index++)
        {
            arguments[index] = parameterTypes[index];
        }

        arguments[^1] = returnType;
        return new VelaType("Fn", arguments);
    }

    private ExpressionResult EmitAwait(AwaitExpressionSyntax awaited, Scope scope)
    {
        _awaits++;
        var future = EmitExpression(awaited.Expression, scope);
        if (!_isEmittingAsyncFunction)
        {
            Report("VEL3019", awaited.AwaitKeyword.Span, "'await' is only valid inside an async function.", "Mark the containing function with 'async'.");
        }

        if (!future.Type.IsFuture)
        {
            Report("VEL3019", awaited.Expression.Span, $"Cannot await expression of type '{future.Type}'.", "Await a Future<T> returned by an async function or asynchronous core operation.");
            return new ExpressionResult(VelaType.Unknown, $"await {future.Code}");
        }

        return new ExpressionResult(future.Type.TypeArguments[0], $"await {future.Code}");
    }

    private ExpressionResult EmitLiteral(LiteralExpressionSyntax literal)
    {
        var token = literal.LiteralToken;
        return token.Kind switch
        {
            TokenKind.IntegerLiteral => EmitIntegerLiteral(literal),
            TokenKind.FloatLiteral => EmitRealLiteral(token),
            TokenKind.StringLiteral => new ExpressionResult(VelaType.Text, QuoteString((string?)token.Value ?? string.Empty), IsConstant: true),
            TokenKind.TrueKeyword => new ExpressionResult(VelaType.Bool, "true", IsConstant: true),
            TokenKind.FalseKeyword => new ExpressionResult(VelaType.Bool, "false", IsConstant: true),
            TokenKind.NilKeyword => new ExpressionResult(VelaType.Nil, "null"),
            _ => UnsupportedExpression(literal)
        };
    }

    private ExpressionResult EmitIntegerLiteral(LiteralExpressionSyntax literal)
    {
        var token = literal.LiteralToken;
        var value = token.Value is long parsed ? parsed : 0L;
        switch (token.Text[^1])
        {
            case 'L' or 'l':
                return new ExpressionResult(VelaType.Long, value.ToString(CultureInfo.InvariantCulture) + "L", IsConstant: true) { Range = ValueRange.Of(value) };
            case 'U' or 'u':
                if (value > uint.MaxValue)
                {
                    Report("VEL3008", token.Span, "Integer literal is outside the UInt range.", "Use an 'L' suffix for a Long literal.");
                    value = 0;
                }

                return new ExpressionResult(VelaType.UInt, value.ToString(CultureInfo.InvariantCulture) + "U", IsConstant: true);
        }

        if (value > int.MaxValue)
        {
            Report("VEL3008", token.Span, "Integer literal is outside the Int range.", $"Add an 'L' suffix for a Long literal, for example {token.Text}L.");
            return new ExpressionResult(VelaType.Int, "0");
        }

        return IntConstantResult((int)value);
    }

    /// <summary>Emits a real literal in C# syntax: separators removed, the Vela suffix kept (C# uses the same f, d, m).</summary>
    private static ExpressionResult EmitRealLiteral(SyntaxToken token)
    {
        var text = token.Text.Contains('_', StringComparison.Ordinal) ? token.Text.Replace("_", string.Empty, StringComparison.Ordinal) : token.Text;
        return text[^1] switch
        {
            'f' or 'F' => new ExpressionResult(VelaType.Float, text, IsConstant: true),
            'm' or 'M' => new ExpressionResult(VelaType.Decimal, text, IsConstant: true),
            'd' or 'D' => new ExpressionResult(VelaType.Double, text, IsConstant: true),
            _ => new ExpressionResult(VelaType.Double, text + "d", IsConstant: true)
        };
    }

    /// <summary>Creates a folded Int constant; negative values are parenthesized so they compose safely.</summary>
    private static ExpressionResult IntConstantResult(int value)
    {
        var literal = value.ToString(CultureInfo.InvariantCulture);
        return new ExpressionResult(VelaType.Int, value < 0 ? $"({literal})" : literal, value, IsConstant: true);
    }

    /// <summary>Evaluates Int arithmetic at compile time when the result is exact and cannot fail at runtime.</summary>
    private static bool TryFoldIntArithmetic(TokenKind operation, int left, int right, out int result)
    {
        long value;
        switch (operation)
        {
            case TokenKind.Plus:
                value = (long)left + right;
                break;
            case TokenKind.Minus:
                value = (long)left - right;
                break;
            case TokenKind.Star:
                value = (long)left * right;
                break;
            case TokenKind.Slash when right != 0:
                value = (long)left / right;
                break;
            case TokenKind.Percent when right != 0:
                value = (long)left % right;
                break;
            case TokenKind.Ampersand:
                value = left & right;
                break;
            case TokenKind.Pipe:
                value = left | right;
                break;
            case TokenKind.Caret:
                value = left ^ right;
                break;
            case TokenKind.LessLess when right is >= 0 and < 32:
                value = left << right;
                break;
            case TokenKind.GreaterGreater when right is >= 0 and < 32:
                value = left >> right;
                break;
            default:
                result = 0;
                return false;
        }

        // Overflowing or dividing expressions keep their runtime check so program behavior is unchanged.
        if (value is < int.MinValue or > int.MaxValue)
        {
            result = 0;
            return false;
        }

        result = (int)value;
        return true;
    }

    private ExpressionResult EmitName(NameExpressionSyntax name, Scope scope)
    {
        if (name.Identifier.Text == "self" && _currentObject is not null)
        {
            return new ExpressionResult(_currentObject.ToType(), "this") { Pure = _optimize ? new PureValue("this") : null };
        }

        if (scope.TryLookup(name.Identifier.Text, out var variable))
        {
            variable.IsRead = true;
            Reference(name.Span, variable.Semantic);
            _namesUsed?.Add(variable);
            if (variable.Value is { } known)
            {
                return known;
            }

            var read = new ExpressionResult(variable.Type, variable.CSharpCode, variable.IntConstant, variable.IsConstant);
            return !_optimize || variable.Kind == BindingKind.Synthetic ? read : read with
            {
                Range = HasRange(variable.Type) ? RangeOf(variable, scope) : null,
                Pure = VariableRead(variable)
            };
        }

        var constantKey = _modules.ConstantKey(name.Identifier);
        if (_constants.TryGetValue(constantKey, out var constant))
        {
            ReferenceConstant(name.Identifier, constantKey);
            return EvaluateConstant(constant);
        }

        var functionKey = _modules.FunctionKey(name.Identifier);
        if (_functions.TryGetValue(functionKey, out var function))
        {
            return EmitFunctionName(name.Identifier, functionKey, function);
        }

        var typeKey = _modules.TypeKey(name.Identifier);
        if (FindDeclaredType(typeKey) is not null)
        {
            ReferenceType(name.Identifier, typeKey);
            return new ExpressionResult(VelaType.Unknown, EscapeIdentifier(typeKey));
        }

        Report("VEL3001", name.Span, $"Unknown name '{name.Identifier.Text}'.", "Declare the name before using it or correct the spelling.");
        return new ExpressionResult(VelaType.Unknown, EscapeIdentifier(name.Identifier.Text));
    }

    /// <summary>Emits a function that is used as a value. A generic function has no type until it is called.</summary>
    private ExpressionResult EmitFunctionName(SyntaxToken name, string key, FunctionSymbol function)
    {
        _modules.CheckFunction(name, key);
        ReferenceTopLevel(name, key);
        var syntax = function.Syntax;
        ReportAttributeUse(syntax.Attributes ?? [], name.Span, $"function '{syntax.Identifier.Text}'");
        var code = (CurrentOwner is null ? "" : "Program.") + EscapeIdentifier(key);
        if (function.GenericNames.Length != 0)
        {
            return new ExpressionResult(VelaType.Unknown, code);
        }

        var returnType = ResolveType(syntax.ReturnType, [], syntax.Identifier.Span, defaultType: VelaType.Unit, allowVoid: true);
        var type = CreateFunctionType(
            [.. syntax.Parameters.Select(parameter => ResolveType(parameter.Type, [], parameter.Type.Span))],
            syntax.AsyncKeyword is null ? returnType : new VelaType("Future", [returnType]));
        return VelaCallbackEmitter.IsSupportedSignature(type)
            ? new ExpressionResult(type, $"(({CSharpType(type)}){code})")
            : new ExpressionResult(VelaType.Unknown, code);
    }

    private ExpressionResult EmitMember(MemberAccessExpressionSyntax member, Scope scope)
    {
        if (ResolveEnum(member.Receiver, scope, out var enumName) is { } enumSymbol)
        {
            var enumText = DescribeSource(member.Receiver);
            var enumMember = enumSymbol.Syntax.Members.FirstOrDefault(candidate => candidate.Identifier.Text == member.Member.Text);
            ReferenceType(enumName, enumSymbol.Key);
            ReferenceMember(member.Member, enumSymbol.Key);
            if (enumMember is not null)
            {
                ReportAttributeUse(enumSymbol.Syntax.Attributes ?? [], enumName.Span, $"enum '{enumSymbol.DisplayName}'");
                ReportAttributeUse(enumMember.Attributes ?? [], member.Member.Span, $"enum member '{enumSymbol.DisplayName}.{member.Member.Text}'");
                var code = $"{EscapeIdentifier(enumSymbol.Key)}.{EscapeIdentifier(member.Member.Text)}";
                if (enumMember.Fields is not { Count: > 0 })
                {
                    return new ExpressionResult(enumSymbol.ToType(), code);
                }

                // Without its data, a variant is the function that creates it.
                var constructor = CreateFunctionType(GetAlgebraicLayout(enumSymbol).Variants[member.Member.Text].FieldTypes, enumSymbol.ToType());
                if (VelaCallbackEmitter.IsSupportedSignature(constructor))
                {
                    return new ExpressionResult(constructor, $"(({CSharpType(constructor)}){code})");
                }

                Report("VEL3009", member.Member.Span, $"Variant '{enumText}.{member.Member.Text}' carries data.", $"Construct it with '{enumText}.{member.Member.Text}(...)'.");
                return new ExpressionResult(VelaType.Unknown, code);
            }

            Report("VEL3009", member.Member.Span, $"Enum '{enumText}' does not contain case '{member.Member.Text}'.", "Use a declared enum member.");
            return new ExpressionResult(VelaType.Unknown, $"{EscapeIdentifier(enumSymbol.Key)}.{EscapeIdentifier(member.Member.Text)}");
        }

        if (ResolveModule(member.Receiver, scope) is { } module)
        {
            return EmitModuleMember(member.Member, module);
        }

        var receiver = EmitExpression(member.Receiver, scope);
        if (RuntimeExceptionRanks.ContainsKey(receiver.Type.Name))
        {
            var sourceLocationVariable = "__velaSourceLocation" + (_runtimeExceptionMemberIdentifier++).ToString(CultureInfo.InvariantCulture);
            return member.Member.Text switch
            {
                "message" => new ExpressionResult(VelaType.Text, $"{receiver.Code}.Message"),
                "source_location" => new ExpressionResult(new VelaType("Option", [VelaType.Text]), $"{receiver.Code}.SourceLocation is {{ }} {sourceLocationVariable} ? Option.Some({sourceLocationVariable}) : Option.None<string>()"),
                _ => ReportUnknownRuntimeExceptionMember(member, receiver)
            };
        }

        if (receiver.Type.IsSameAs(VelaType.ProcessResult))
        {
            return member.Member.Text switch
            {
                "exit_code" => new ExpressionResult(VelaType.Int, $"{receiver.Code}.ExitCode"),
                "stdout" => new ExpressionResult(VelaType.Text, $"{receiver.Code}.StandardOutput"),
                "stderr" => new ExpressionResult(VelaType.Text, $"{receiver.Code}.StandardError"),
                "timed_out" => new ExpressionResult(VelaType.Bool, $"{receiver.Code}.TimedOut"),
                "truncated" => new ExpressionResult(VelaType.Bool, $"{receiver.Code}.Truncated"),
                _ => ReportUnsupportedMember(member, receiver)
            };
        }

        if (receiver.Type.IsSameAs(VelaType.HttpRequest))
        {
            return member.Member.Text switch
            {
                "body" => new ExpressionResult(VelaType.Text, $"{receiver.Code}.Body"),
                "path" => new ExpressionResult(VelaType.Text, $"{receiver.Code}.Path"),
                "method" => new ExpressionResult(VelaType.Text, $"{receiver.Code}.Method"),
                "subject" => new ExpressionResult(VelaType.Text, $"{receiver.Code}.Subject"),
                "cancellation" => new ExpressionResult(VelaType.Cancellation, $"{receiver.Code}.Cancellation"),
                _ => ReportUnsupportedMember(member, receiver)
            };
        }

        if (receiver.Type.IsSameAs(VelaType.GrpcCall))
        {
            return member.Member.Text switch
            {
                "method" => new ExpressionResult(VelaType.Text, $"{receiver.Code}.Method"),
                "peer" => new ExpressionResult(VelaType.Text, $"{receiver.Code}.Peer"),
                "cancellation" => new ExpressionResult(VelaType.Cancellation, $"{receiver.Code}.Cancellation"),
                _ => ReportUnsupportedMember(member, receiver)
            };
        }

        if (receiver.Type.IsSameAs(VelaType.AppResponse))
        {
            return member.Member.Text switch
            {
                "status" => new ExpressionResult(VelaType.Int, $"{receiver.Code}.Status"),
                "body" => new ExpressionResult(VelaType.Text, $"{receiver.Code}.Body"),
                _ => ReportUnsupportedMember(member, receiver)
            };
        }

        if (receiver.Type is { Name: "AppTest", TypeArguments: [var testedState, _] })
        {
            return member.Member.Text == "state" ? new ExpressionResult(testedState, $"{receiver.Code}.State") : ReportUnsupportedMember(member, receiver);
        }

        if (receiver.Type.IsSameAs(VelaType.GrpcError))
        {
            return member.Member.Text switch
            {
                "code" => new ExpressionResult(VelaType.Text, $"{receiver.Code}.Code"),
                "message" => new ExpressionResult(VelaType.Text, $"{receiver.Code}.Message"),
                _ => ReportUnsupportedMember(member, receiver)
            };
        }

        if (receiver.Type.IsSameAs(VelaType.HttpResponse) || receiver.Type.IsSameAs(VelaType.HttpStream))
        {
            return member.Member.Text switch
            {
                "status" => new ExpressionResult(VelaType.Int, $"{receiver.Code}.StatusCode"),
                "body" when receiver.Type.IsSameAs(VelaType.HttpResponse) => new ExpressionResult(VelaType.Text, $"{receiver.Code}.Body"),
                "headers" => new ExpressionResult(VelaType.Text, $"{receiver.Code}.Headers"),
                "url" => new ExpressionResult(VelaType.Text, $"{receiver.Code}.FinalUrl"),
                _ => ReportUnsupportedMember(member, receiver)
            };
        }

        if (_records.TryGetValue(receiver.Type.Name, out var record))
        {
            var field = record.Syntax.Members.OfType<RecordFieldSyntax>().FirstOrDefault(candidate => candidate.Identifier.Text == member.Member.Text);
            if (field is not null)
            {
                _modules.CheckMember(member.Member, field.Visibility, receiver.Type, CurrentOwner);
                ReferenceMember(member.Member, record.Key);
                ReportAttributeUse(field.Attributes ?? [], member.Member.Span, $"field '{record.DisplayName}.{member.Member.Text}'");
                var substitutions = CreateGenericSubstitutions(record.GenericNames, receiver.Type.TypeArguments.ToArray());
                var fieldType = ResolveType(field.Type, record.GenericNames, field.Type.Span).Substitute(substitutions);
                return FieldRead(receiver, fieldType, record.Key, member.Member.Text, isMutable: false);
            }
        }

        if (_objects.TryGetValue(receiver.Type.Name, out var objectSymbol) && objectSymbol.Syntax.Kind != ObjectDeclarationKind.Interface)
        {
            var field = objectSymbol.Syntax.Members.OfType<ObjectFieldSyntax>().FirstOrDefault(candidate => candidate.Identifier.Text == member.Member.Text);
            if (field is not null)
            {
                _modules.CheckMember(member.Member, field.Visibility, receiver.Type, CurrentOwner);
                ReferenceMember(member.Member, objectSymbol.Key);
                ReportAttributeUse(field.Attributes ?? [], member.Member.Span, $"field '{objectSymbol.DisplayName}.{member.Member.Text}'");
                var substitutions = CreateGenericSubstitutions(objectSymbol.GenericNames, receiver.Type.TypeArguments.ToArray());
                var fieldType = ResolveType(field.Type, objectSymbol.GenericNames, field.Type.Span).Substitute(substitutions);
                return FieldRead(receiver, fieldType, objectSymbol.Key, member.Member.Text, field.IsMutable);
            }
        }

        if (receiver.Type.IsOptional && receiver.Type.TypeArguments.Count == 1)
        {
            return member.Member.Text switch
            {
                "has_value" => new ExpressionResult(VelaType.Bool, $"{receiver.Code}.HasValue"),
                "value" => new ExpressionResult(receiver.Type.TypeArguments[0], $"VelaGuards.RequireValue({receiver.Code}, {SourceLocationCode(member)})"),
                _ => ReportUnknownOptionalMember(member, receiver)
            };
        }

        if (member.Member.Text == "count" && HasCountProperty(receiver.Type))
        {
            return CountRead(receiver, VelaType.WholeNumber, "Count");
        }

        if (member.Member.Text == "capacity" && HasCapacityProperty(receiver.Type))
        {
            return new ExpressionResult(VelaType.WholeNumber, $"{receiver.Code}.Capacity");
        }

        if (member.Member.Text == "length" && receiver.Type.Name == "Array")
        {
            return CountRead(receiver, VelaType.Int, "Length");
        }

        Report("VEL3009", member.Member.Span, $"Type '{receiver.Type}' does not contain member '{member.Member.Text}'.", "Use a declared record field or correct the member name.");
        return new ExpressionResult(VelaType.Unknown, $"{receiver.Code}.{EscapeIdentifier(member.Member.Text)}");
    }

    private ExpressionResult ReportUnknownOptionalMember(MemberAccessExpressionSyntax member, ExpressionResult receiver)
    {
        Report("VEL3009", member.Member.Span, $"Option does not contain member '{member.Member.Text}'.", "Use 'has_value' to test the option or 'value' to read the contained value.");
        return new ExpressionResult(VelaType.Unknown, $"{receiver.Code}.{EscapeIdentifier(member.Member.Text)}");
    }

    private ExpressionResult ReportUnsupportedMember(MemberAccessExpressionSyntax member, ExpressionResult receiver)
    {
        Report("VEL3009", member.Member.Span, $"Type '{receiver.Type}' does not contain member '{member.Member.Text}'.", "Use one of the documented fields for this value.");
        return new ExpressionResult(VelaType.Unknown, "default");
    }

    private ExpressionResult ReportUnknownRuntimeExceptionMember(MemberAccessExpressionSyntax member, ExpressionResult receiver)
    {
        Report("VEL3009", member.Member.Span, $"Runtime exception '{receiver.Type}' does not contain member '{member.Member.Text}'.", "Use 'message' or 'source_location'.");
        return new ExpressionResult(VelaType.Unknown, $"{receiver.Code}.{EscapeIdentifier(member.Member.Text)}");
    }


    private ExpressionResult EmitUnary(UnaryExpressionSyntax unary, Scope scope)
    {
        if (unary.OperatorToken.Kind == TokenKind.Minus
            && unary.Operand is LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long magnitude } }
            && magnitude == -(long)int.MinValue)
        {
            return IntConstantResult(int.MinValue);
        }

        var operand = EmitExpression(unary.Operand, scope);
        if (unary.OperatorToken.Kind == TokenKind.Minus && operand.IntConstant is int constant && constant != int.MinValue)
        {
            return IntConstantResult(-constant);
        }

        if (unary.OperatorToken.Kind == TokenKind.Minus
            && unary.Operand is LiteralExpressionSyntax
            && operand.Type.Name is "Long" or "Float" or "Double" or "Decimal")
        {
            // A literal is at most the type's maximum, so its negation is always representable and finite.
            return new ExpressionResult(operand.Type, $"(-{operand.Code})", IsConstant: true)
            {
                Range = operand.Range is { } positive ? ValueRange.Of(-positive.Min) : null
            };
        }

        if (unary.OperatorToken.Kind == TokenKind.Minus && IsNumericGeneric(operand.Type))
        {
            return new ExpressionResult(operand.Type, $"VelaNumeric.Negate({operand.Code}, {SourceLocationCode(unary)})");
        }

        if (unary.OperatorToken.Kind == TokenKind.Bang)
        {
            RequireBoolOperand(operand, unary.Operand, "!");
            return new ExpressionResult(VelaType.Bool, $"!({operand.Code})", IsConstant: operand.IsConstant);
        }

        if (unary.OperatorToken.Kind == TokenKind.Tilde)
        {
            if (operand.IntConstant is int intValue)
            {
                return IntConstantResult(~intValue);
            }

            if (IsIntegralType(operand.Type))
            {
                // Bitwise complement cannot overflow, so it lowers to the plain C# operator.
                return new ExpressionResult(operand.Type, $"~({operand.Code})", IsConstant: operand.IsConstant);
            }

            Report("VEL3002", unary.Span, $"Operator '~' cannot be applied to {operand.Type}.", "Use '~' with Int, UInt, or Long values.");
            return new ExpressionResult(VelaType.Unknown, $"~({operand.Code})");
        }

        if (unary.OperatorToken.Kind == TokenKind.Minus && operand.Type.IsNumeric && !operand.Type.IsSameAs(VelaType.UInt))
        {
            if (_optimize && IsReal(operand.Type))
            {
                return EmitRealNegation(unary, operand);
            }

            if (_optimize && HasRange(operand.Type) && !RangeOf(operand).Contains(FullRange(operand.Type).Min))
            {
                var range = RangeOf(operand);
                return new ExpressionResult(operand.Type, $"(-{operand.Code})")
                {
                    CheckedCode = operand.IsChecked ? $"(-{operand.CheckedCode})" : null!,
                    Range = new ValueRange(-range.Max, -range.Min),
                    Pure = PureOf(operand) is { } value ? PureValue.From($"(-{value.Code})", value) : null
                };
            }

            return new ExpressionResult(operand.Type, $"VelaNumeric.Negate({operand.Code}, {SourceLocationCode(unary)})");
        }

        Report("VEL3002", unary.Span, $"Operator '{unary.OperatorToken.Text}' cannot be applied to {operand.Type}.");
        return new ExpressionResult(VelaType.Unknown, $"{unary.OperatorToken.Text}{operand.Code}");
    }

    private ExpressionResult EmitBinary(MirValue instruction, Scope scope)
    {
        var binary = (BinaryExpressionSyntax)instruction.Source;
        var operation = binary.OperatorToken.Kind;
        var left = EmitExpression(instruction.Inputs[0], scope);
        var rightScope = scope;
        if (_optimize && operation is TokenKind.AmpersandAmpersand or TokenKind.PipePipe)
        {
            // The right operand only runs when the left one did not decide the result.
            rightScope = new Scope(scope);
            Assume(binary.Left, operation == TokenKind.AmpersandAmpersand, rightScope);
        }

        var right = EmitExpression(instruction.Inputs[1], rightScope);

        if (operation is TokenKind.AmpersandAmpersand or TokenKind.PipePipe)
        {
            // C#'s && and || short-circuit exactly like Vela's, so they are emitted directly.
            RequireBoolOperand(left, binary.Left, binary.OperatorToken.Text);
            RequireBoolOperand(right, binary.Right, binary.OperatorToken.Text);
            return new ExpressionResult(VelaType.Bool, $"({left.Code} {binary.OperatorToken.Text} {right.Code})", IsConstant: left.IsConstant && right.IsConstant);
        }

        if (IsGenericParameter(left.Type) || IsGenericParameter(right.Type))
        {
            return EmitGenericBinary(binary, left, right, operation);
        }

        if (operation is TokenKind.Ampersand or TokenKind.Pipe or TokenKind.Caret
            or TokenKind.LessLess or TokenKind.GreaterGreater)
        {
            return EmitBitwise(binary, left, right, operation);
        }

        if (operation is TokenKind.EqualsEquals or TokenKind.BangEquals)
        {
            EnsureComparable(left.Type, right.Type, binary.Span);
            var optionComparedWithNil = left.Type.IsOptional && right.Type.IsSameAs(VelaType.Nil) ? left
                : right.Type.IsOptional && left.Type.IsSameAs(VelaType.Nil) ? right
                : null;
            if (optionComparedWithNil is not null)
            {
                // Option is a struct with no null representation: comparing it with nil tests for emptiness.
                var test = operation == TokenKind.EqualsEquals ? "IsNone" : "HasValue";
                return new ExpressionResult(VelaType.Bool, $"({optionComparedWithNil.Code}).{test}");
            }

            if (left.Type.IsNumeric && right.Type.IsNumeric)
            {
                var comparisonType = instruction.Promote(GetNumericResultType(left.Type, right.Type, binary.Span));
                return new ExpressionResult(VelaType.Bool, $"{CoerceNumeric(comparisonType, left, binary.Left)} {binary.OperatorToken.Text} {CoerceNumeric(comparisonType, right, binary.Right)}");
            }

            if (left.Type.IsSameAs(right.Type) && !left.Type.IsSameAs(VelaType.Nil)
                && !left.Type.IsSameAs(VelaType.Text) && !left.Type.IsSameAs(VelaType.Bool)
                && !left.Type.IsSameAs(VelaType.Any))
            {
                // Structs, options, results and generic parameters need value
                // equality even when their CLR types do not overload ==.
                var comparison = $"global::System.Collections.Generic.EqualityComparer<{CSharpType(left.Type)}>.Default.Equals({left.Code}, {right.Code})";
                return new ExpressionResult(VelaType.Bool, operation == TokenKind.EqualsEquals ? comparison : $"!{comparison}");
            }

            return new ExpressionResult(VelaType.Bool, $"{left.Code} {binary.OperatorToken.Text} {right.Code}");
        }

        if (operation is TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual)
        {
            if (!left.Type.IsNumeric || !right.Type.IsNumeric)
            {
                Report("VEL3002", binary.Span, $"Operator '{binary.OperatorToken.Text}' requires numeric operands.");
            }

            var comparisonType = instruction.Promote(GetNumericResultType(left.Type, right.Type, binary.Span));
            return new ExpressionResult(VelaType.Bool, $"{CoerceNumeric(comparisonType, left, binary.Left)} {binary.OperatorToken.Text} {CoerceNumeric(comparisonType, right, binary.Right)}");
        }

        if (operation == TokenKind.Plus && left.Type.IsSameAs(VelaType.Text) && right.Type.IsSameAs(VelaType.Text))
        {
            // Concatenating constant strings is itself a C# constant, folded by the C# compiler.
            return new ExpressionResult(VelaType.Text, $"{left.Code} + {right.Code}", IsConstant: left.IsConstant && right.IsConstant);
        }

        if (left.Type.IsNumeric && right.Type.IsNumeric)
        {
            var type = instruction.Promote(GetNumericResultType(left.Type, right.Type, binary.Span));
            if (left.IntConstant is int leftConstant && right.IntConstant is int rightConstant)
            {
                if (TryFoldIntArithmetic(operation, leftConstant, rightConstant, out var folded))
                {
                    return IntConstantResult(folded);
                }

                // The runtime check is kept (behavior is unchanged), but the failure is certain: say so now.
                var reason = rightConstant == 0 && operation is TokenKind.Slash or TokenKind.Percent
                    ? "divides by zero"
                    : "overflows Int";
                _diagnostics.ReportWarning("VELW004", binary.Span, $"This constant expression always {reason} at run time.", "Use a Long literal (for example 2147483648L) or fix the operands.");
            }

            return EmitArithmetic(binary, type, ConvertNumeric(type, left, binary.Left), ConvertNumeric(type, right, binary.Right));
        }

        Report("VEL3002", binary.Span, $"Operator '{binary.OperatorToken.Text}' cannot be applied to {left.Type} and {right.Type}.");
        return new ExpressionResult(VelaType.Unknown, $"{left.Code} {binary.OperatorToken.Text} {right.Code}");
    }

    private static bool IsIntegralType(VelaType type) =>
        type.IsSameAs(VelaType.Int) || type.IsSameAs(VelaType.UInt) || type.IsSameAs(VelaType.Long);

    /// <summary>
    /// Lowers <c>&amp;</c>, <c>|</c>, <c>^</c>, <c>&lt;&lt;</c> and <c>&gt;&gt;</c>. And/or/xor cannot overflow, so they
    /// emit the plain C# operator; shifts go through <c>VelaNumeric</c> because Vela validates the shift count
    /// instead of masking it like C#. Integer literals widen to the other operand's type, as in arithmetic.
    /// </summary>
    private ExpressionResult EmitBitwise(BinaryExpressionSyntax binary, ExpressionResult left, ExpressionResult right, TokenKind operation)
    {
        if (operation is TokenKind.LessLess or TokenKind.GreaterGreater)
        {
            if (!IsIntegralType(left.Type) || !right.Type.IsSameAs(VelaType.Int))
            {
                Report("VEL3002", binary.Span, $"Operator '{binary.OperatorToken.Text}' requires an Int, UInt, or Long value and an Int shift count.", "Write for example 'flags << 2' or 'value >> 1'.");
                return new ExpressionResult(VelaType.Unknown, $"({left.Code} {binary.OperatorToken.Text} {right.Code})");
            }

            if (left.IntConstant is int leftConstant && right.IntConstant is int countConstant
                && TryFoldIntArithmetic(operation, leftConstant, countConstant, out var foldedShift))
            {
                return IntConstantResult(foldedShift);
            }

            var shiftMethod = operation == TokenKind.LessLess ? "ShiftLeft" : "ShiftRight";
            if (_optimize && right.IntConstant is int shift && shift >= 0 && shift < (left.Type.IsSameAs(VelaType.Long) ? 64 : 32))
            {
                // A constant count in the range of the type needs no test.
                var known = HasRange(left.Type) && operation == TokenKind.GreaterGreater ? RangeOf(left) : (ValueRange?)null;
                return new ExpressionResult(left.Type, $"({left.Code} {binary.OperatorToken.Text} {right.Code})")
                {
                    Range = known is { } values ? new ValueRange(values.Min >> shift, values.Max >> shift) : null
                };
            }

            return new ExpressionResult(left.Type, $"VelaNumeric.{shiftMethod}({left.Code}, {right.Code}, {SourceLocationCode(binary.OperatorToken.Span)})");
        }

        if (left.Type.IsSameAs(VelaType.Bool) && right.Type.IsSameAs(VelaType.Bool))
        {
            // Bool &, | and ^ evaluate both operands, unlike the short-circuiting && and ||.
            return new ExpressionResult(VelaType.Bool, $"({left.Code} {binary.OperatorToken.Text} {right.Code})", IsConstant: left.IsConstant && right.IsConstant);
        }

        if (!IsIntegralType(left.Type) || !IsIntegralType(right.Type))
        {
            Report("VEL3002", binary.Span, $"Operator '{binary.OperatorToken.Text}' cannot be applied to {left.Type} and {right.Type}.", "Use bitwise operators with Int, UInt, Long, or Bool values; use '&&' or '||' for short-circuit logic.");
            return new ExpressionResult(VelaType.Unknown, $"({left.Code} {binary.OperatorToken.Text} {right.Code})");
        }

        if (left.IntConstant is int leftValue && right.IntConstant is int rightValue
            && TryFoldIntArithmetic(operation, leftValue, rightValue, out var folded))
        {
            return IntConstantResult(folded);
        }

        var resultType = left.Type.IsSameAs(right.Type)
            ? left.Type
            : left.IntConstant is not null
                ? right.Type
                : right.IntConstant is not null
                    ? left.Type
                    : null;
        if (resultType is null)
        {
            Report("VEL3002", binary.Span, $"Operator '{binary.OperatorToken.Text}' cannot combine {left.Type} with {right.Type}.", "Convert one operand explicitly so both operands share one integer type.");
            return new ExpressionResult(VelaType.Unknown, $"({left.Code} {binary.OperatorToken.Text} {right.Code})");
        }

        return new ExpressionResult(
            resultType,
            $"({CoerceNumeric(resultType, left, binary.Left)} {binary.OperatorToken.Text} {CoerceNumeric(resultType, right, binary.Right)})",
            IsConstant: left.IsConstant && right.IsConstant)
        {
            Range = _optimize && operation == TokenKind.Ampersand && HasRange(resultType) ? MaskRange(left, right) : null
        };
    }

    private void RequireBoolOperand(ExpressionResult operand, SyntaxNode source, string operatorText)
    {
        if (!operand.Type.IsUnknown && !operand.Type.IsSameAs(VelaType.Bool))
        {
            Report("VEL3002", source.Span, $"Operator '{operatorText}' requires Bool operands, but found {operand.Type}.", "Compare the value explicitly, for example 'count > 0'.");
        }
    }

    private ExpressionResult EmitAssignment(AssignmentExpressionSyntax assignment, Scope scope)
    {
        if (assignment.IsCompound)
        {
            Report(
                "VEL3031",
                assignment.EqualsToken.Span,
                $"Compound assignment '{assignment.EqualsToken.Text}' is a statement and has no value.",
                "Write it as its own statement, for example 'total += value;'.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        if (assignment.Target is IndexExpressionSyntax index)
        {
            return EmitIndexedAssignment(index, assignment.Value, scope);
        }

        if (assignment.Target is MemberAccessExpressionSyntax memberTarget)
        {
            return EmitMemberAssignment(memberTarget, assignment.Value, scope);
        }

        if (assignment.Target is not NameExpressionSyntax target)
        {
            Report("VEL3004", assignment.Target.Span, "Only named mutable bindings can be assigned.", "Assign to a variable declared with 'var'.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var value = EmitExpression(assignment.Value, scope);
        if (!scope.TryLookup(target.Identifier.Text, out var variable) && _constants.ContainsKey(_modules.ConstantKey(target.Identifier)))
        {
            Report("VEL3004", target.Span, $"Cannot assign to constant '{target.Identifier.Text}'.", "Declare a 'var' binding if the value must change.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        if (variable is null)
        {
            Report("VEL3001", target.Span, $"Unknown name '{target.Identifier.Text}'.", "Declare the variable before assigning to it.");
            return new ExpressionResult(VelaType.Unknown, $"{EscapeIdentifier(target.Identifier.Text)} = {value.Code}");
        }

        variable.IsAssigned = true;
        Reference(target.Span, variable.Semantic);
        if (!variable.Mutable)
        {
            Report("VEL3004", target.Span, $"Cannot assign to immutable binding '{target.Identifier.Text}'.", "Declare the binding with 'var' if it must change.");
        }

        EnsureAssignable(variable.Type, value.Type, assignment.Value.Span);
        scope.Forget(variable);
        var stored = Coerce(variable.Type, value, assignment.Value);
        return new ExpressionResult(variable.Type, null!)
        {
            Build = () => $"{variable.CSharpCode} = {stored.Code}",
            Store = new PendingStore(stored)
            {
                Local = variable,
                Assign = name => $"{variable.CSharpCode} = {name}",
                Replay = code => $"{variable.CSharpCode} = {code}"
            }
        };
    }

    private ExpressionResult EmitMemberAssignment(MemberAccessExpressionSyntax member, ExpressionSyntax valueSyntax, Scope scope)
    {
        var receiver = EmitExpression(member.Receiver, scope);
        var value = EmitExpression(valueSyntax, scope);
        if (!_objects.TryGetValue(receiver.Type.Name, out var objectSymbol))
        {
            Report("VEL3004", member.Span, "Only mutable object fields can be assigned.", "Assign to a variable, collection element, or mutable class field.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var field = objectSymbol.Syntax.Members.OfType<ObjectFieldSyntax>().FirstOrDefault(candidate => candidate.Identifier.Text == member.Member.Text);
        ReferenceMember(member.Member, objectSymbol.Key);
        if (field is null)
        {
            Report("VEL3009", member.Member.Span, $"Type '{receiver.Type}' does not contain field '{member.Member.Text}'.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        _modules.CheckMember(member.Member, field.Visibility, receiver.Type, CurrentOwner);
        if (!field.IsMutable)
        {
            Report("VEL3004", member.Member.Span, $"Cannot assign to immutable field '{member.Member.Text}'.", "Prefix the field declaration with 'var' to make it mutable.");
        }

        var expected = ResolveType(field.Type, objectSymbol.GenericNames, field.Type.Span);
        EnsureAssignable(expected, value.Type, valueSyntax.Span);
        var stored = Coerce(expected, value, valueSyntax);
        var place = $"{receiver.Code}.{EscapeIdentifier(member.Member.Text)}";
        return new ExpressionResult(expected, null!)
        {
            Build = () => $"{place} = {stored.Code}",
            Store = receiver.Pure is not { } target ? null : new PendingStore(stored)
            {
                Memory = objectSymbol.Key + "." + member.Member.Text,
                Place = target.Code,
                Assign = name => $"{place} = {name}",
                Replay = code => $"{place} = {code}"
            }
        };
    }

    private ExpressionResult EmitIndexedAssignment(IndexExpressionSyntax index, ExpressionSyntax valueSyntax, Scope scope)
    {
        var receiver = EmitExpression(index.Receiver, scope);
        var indexValue = EmitExpression(index.Index, scope);
        var value = EmitExpression(valueSyntax, scope);
        switch (receiver.Type.Name)
        {
            case "List" or "Array" when receiver.Type.TypeArguments.Count == 1:
                EnsureAssignable(VelaType.Int, indexValue.Type, index.Index.Span);
                EnsureAssignable(receiver.Type.TypeArguments[0], value.Type, valueSyntax.Span);
                var element = Coerce(receiver.Type.TypeArguments[0], value, valueSyntax);
                var location = SourceLocationCode(index);
                return new ExpressionResult(receiver.Type.TypeArguments[0], null!)
                {
                    Build = () => $"{receiver.Code}.Set({indexValue.Code}, {element.Code}, {location})",
                    Store = receiver.Pure is not { } target || ElementIndex(indexValue) is not { } place ? null : new PendingStore(element)
                    {
                        Memory = receiver.Type + "[]",
                        Place = $"{target.Code}[{place}]",
                        Assign = name => $"{receiver.Code}.Set({VerifiedIndex(indexValue)}, {name}, {location})",
                        Replay = code => $"VelaReplay.Set({receiver.CheckedCode}, {indexValue.CheckedCode}, {code}, {location})"
                    }
                };
            case "HashMap" when receiver.Type.TypeArguments.Count == 2:
                EnsureAssignable(receiver.Type.TypeArguments[0], indexValue.Type, index.Index.Span);
                EnsureHashable(receiver.Type.TypeArguments[0], index.Index.Span);
                EnsureAssignable(receiver.Type.TypeArguments[1], value.Type, valueSyntax.Span);
                return new ExpressionResult(receiver.Type.TypeArguments[1], $"{receiver.Code}[{indexValue.Code}] = {CoerceCode(receiver.Type.TypeArguments[1], value, valueSyntax)}");
            case "OrderedMap" or "LruCache" when receiver.Type.TypeArguments.Count == 2:
                EnsureAssignable(receiver.Type.TypeArguments[0], indexValue.Type, index.Index.Span);
                EnsureHashable(receiver.Type.TypeArguments[0], index.Index.Span);
                EnsureAssignable(receiver.Type.TypeArguments[1], value.Type, valueSyntax.Span);
                return new ExpressionResult(receiver.Type.TypeArguments[1], $"{receiver.Code}[{indexValue.Code}] = {CoerceCode(receiver.Type.TypeArguments[1], value, valueSyntax)}");
            case "SortedMap" when receiver.Type.TypeArguments.Count == 2:
                EnsureAssignable(receiver.Type.TypeArguments[0], indexValue.Type, index.Index.Span);
                EnsureOrdered(receiver.Type.TypeArguments[0], index.Index.Span);
                EnsureAssignable(receiver.Type.TypeArguments[1], value.Type, valueSyntax.Span);
                return new ExpressionResult(receiver.Type.TypeArguments[1], $"{receiver.Code}[{indexValue.Code}] = {CoerceCode(receiver.Type.TypeArguments[1], value, valueSyntax)}");
            default:
                Report("VEL3009", index.Span, $"Type '{receiver.Type}' does not support indexed assignment.", "Use Vector or HashMap indexing, or call a supported collection method.");
                return new ExpressionResult(VelaType.Unknown, "default");
        }
    }

    private ExpressionResult EmitParenthesized(ParenthesizedExpressionSyntax expression, Scope scope)
    {
        var inner = EmitExpression(expression.Expression, scope);
        if (inner.IntConstant is not null || (_optimize && inner.Build is not null))
        {
            return inner;
        }

        return new ExpressionResult(inner.Type, $"({inner.Code})", IsConstant: inner.IsConstant)
        {
            CheckedCode = inner.IsChecked ? $"({inner.CheckedCode})" : null!,
            Range = inner.Range,
            Pure = inner.Pure,
            Wide = inner.Wide
        };
    }

    private ExpressionResult EmitTuple(TupleExpressionSyntax tuple, Scope scope)
    {
        var elements = tuple.Elements.Select(element => EmitExpression(element, scope)).ToArray();
        if (elements.Length is < 2 or > 8)
        {
            Report("VEL3025", tuple.Span, "Tuple expressions require between two and eight elements.", "Use a record for larger structured values.");
        }

        return new ExpressionResult(new VelaType("Tuple", elements.Select(static element => element.Type).ToArray()), $"({string.Join(", ", elements.Select(static element => element.Code))})");
    }

    private ExpressionResult EmitCall(CallExpressionSyntax call, Scope scope)
    {
        if (call.Callee is MemberAccessExpressionSyntax member)
        {
            return EmitMemberMethodCall(call, member, scope);
        }

        if (call.Callee is not NameExpressionSyntax name)
        {
            Report("VEL3005", call.Callee.Span, "Only named functions, records, and collection methods can be called.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var arguments = call.Arguments.Select(argument => EmitExpression(argument.Expression, scope)).ToArray();
        var explicitTypes = call.TypeArguments.Select(type => ResolveType(type, CurrentGenericNames, type.Span)).ToArray();
        // A local name hides every other declaration, as it does when it is read.
        if (scope.TryLookup(name.Identifier.Text, out var callback) && string.Equals(callback.Type.Name, "Fn", StringComparison.Ordinal))
        {
            callback.IsRead = true;
            Reference(name.Span, callback.Semantic);
            return EmitFunctionValueCall(call, name, callback, arguments, explicitTypes);
        }

        if (name.Identifier.Text == "print")
        {
            if (arguments.Length != 1)
            {
                Report("VEL3006", call.Span, "Function 'print' expects exactly one argument.");
            }

            var printedValue = arguments.Length == 0 ? "string.Empty" : arguments[0].Code;
            return new ExpressionResult(VelaType.Unit, $"Console.WriteLine({printedValue})");
        }

        if (TryGetNumericType(name.Identifier.Text, out var numericType))
        {
            return EmitNumericConversion(call, arguments, explicitTypes, numericType);
        }

        if (name.Identifier.Text is "unbox" or "try_unbox")
        {
            return EmitUnbox(call, arguments, explicitTypes, name.Identifier.Text == "try_unbox");
        }

        if (name.Identifier.Text is "some" or "none" or "ok" or "err")
        {
            return EmitAlgebraicConstruction(call, name.Identifier.Text, arguments, explicitTypes);
        }

        if (IsCollectionConstructor(name.Identifier.Text))
        {
            return EmitCollectionConstruction(call, name.Identifier.Text, arguments, explicitTypes);
        }

        var functionKey = _modules.FunctionKey(name.Identifier);
        if (_functions.TryGetValue(functionKey, out var function))
        {
            _modules.CheckFunction(name.Identifier, functionKey);
            ReferenceTopLevel(name.Identifier, functionKey);
            return EmitFunctionCall(call, function, arguments, explicitTypes);
        }

        if (EmitConstruction(call, name.Identifier, _modules.TypeKey(name.Identifier), arguments, explicitTypes) is { } constructed)
        {
            return constructed;
        }

        Report("VEL3005", name.Span, $"Unknown function or record '{name.Identifier.Text}'.", "Declare it before calling it or correct the spelling.");
        return new ExpressionResult(VelaType.Unknown, $"{EscapeIdentifier(name.Identifier.Text)}({string.Join(", ", arguments.Select(static argument => argument.Code))})");
    }

    private ExpressionResult EmitFunctionValueCall(
        CallExpressionSyntax call,
        NameExpressionSyntax name,
        VariableSymbol callback,
        ExpressionResult[] arguments,
        VelaType[] explicitTypes)
    {
        if (explicitTypes.Length != 0)
        {
            Report("VEL3006", call.Span, "Function values do not accept explicit type arguments.");
        }

        var parameterTypes = callback.Type.TypeArguments.Take(callback.Type.TypeArguments.Count - 1).ToArray();
        var returnType = callback.Type.TypeArguments[^1];
        if (arguments.Length != parameterTypes.Length)
        {
            Report("VEL3006", call.Span, $"Function value '{name.Identifier.Text}' expects {parameterTypes.Length} argument(s), but received {arguments.Length}.");
        }

        var argumentCodes = new List<string>();
        for (var index = 0; index < arguments.Length; index++)
        {
            if (index < parameterTypes.Length)
            {
                EnsureAssignable(parameterTypes[index], arguments[index].Type, call.Arguments[index].Span);
                argumentCodes.Add(CoerceCode(parameterTypes[index], arguments[index], call.Arguments[index]));
            }
            else
            {
                argumentCodes.Add(arguments[index].Code);
            }
        }

        var target = callback.CSharpCode;
        return new ExpressionResult(returnType, $"{target}({string.Join(", ", argumentCodes)})");
    }

    private ExpressionResult EmitNumericConversion(CallExpressionSyntax call, ExpressionResult[] arguments, VelaType[] explicitTypes, VelaType targetType)
    {
        if (explicitTypes.Length != 0)
        {
            Report("VEL3006", call.Span, $"Conversion '{targetType}' does not accept type arguments.");
        }

        if (arguments.Length != 1)
        {
            Report("VEL3006", call.Span, $"Conversion '{targetType}' expects exactly one numeric argument.");
        }

        var argument = arguments.Length == 0 ? new ExpressionResult(VelaType.Int, "0") : arguments[0];
        if (!argument.Type.IsNumeric && !IsNumericGeneric(argument.Type))
        {
            Report("VEL3002", call.Arguments.Count == 0 ? call.Span : call.Arguments[0].Span, $"Conversion '{targetType}' requires a numeric value.");
        }

        if (_optimize && argument.Type.IsNumeric && (HasRange(targetType) || !targetType.IsSameAs(argument.Type)))
        {
            return ConvertNumeric(targetType, argument, call);
        }

        var method = targetType.Name switch
        {
            "Int" => "ToInt",
            "UInt" => "ToUInt",
            "Long" => "ToLong",
            "Float" => "ToFloat",
            "Double" => "ToDouble",
            "Decimal" => "ToDecimal",
            _ => throw new InvalidOperationException($"Unsupported numeric conversion '{targetType}'.")
        };
        return new ExpressionResult(targetType, $"VelaNumeric.{method}({argument.Code}, {SourceLocationCode(call)})");
    }

    private ExpressionResult EmitUnbox(CallExpressionSyntax call, ExpressionResult[] arguments, VelaType[] explicitTypes, bool optional)
    {
        if (explicitTypes.Length != 1)
        {
            Report("VEL3006", call.Span, $"Function '{(optional ? "try_unbox" : "unbox")}' expects exactly one type argument.");
        }

        if (arguments.Length != 1)
        {
            Report("VEL3006", call.Span, $"Function '{(optional ? "try_unbox" : "unbox")}' expects exactly one boxed value.");
        }

        var targetType = explicitTypes.Length == 0 ? VelaType.Unknown : explicitTypes[0];
        var argument = arguments.Length == 0 ? new ExpressionResult(VelaType.Any, "null") : arguments[0];
        EnsureAssignable(VelaType.Any, argument.Type, call.Arguments.Count == 0 ? call.Span : call.Arguments[0].Span);
        var typeArgument = CSharpType(targetType);
        var code = optional
            ? $"VelaAny.TryUnbox<{typeArgument}>({argument.Code})"
            : $"VelaAny.Unbox<{typeArgument}>({argument.Code}, {SourceLocationCode(call)})";
        return new ExpressionResult(optional ? new VelaType("Option", [targetType]) : targetType, code);
    }

    private ExpressionResult EmitAlgebraicConstruction(
        CallExpressionSyntax call,
        string factory,
        ExpressionResult[] arguments,
        VelaType[] explicitTypes)
    {
        if (call.Arguments.Any(static argument => argument.IsNamed))
        {
            Report("VEL3023", call.Span, $"Factory '{factory}' accepts positional arguments only.", "Remove the argument name and keep the explicit generic type arguments.");
        }

        var isOption = factory is "some" or "none";
        var expectedTypeCount = isOption ? 1 : 2;
        var expectedArgumentCount = factory == "none" ? 0 : 1;
        if (explicitTypes.Length != expectedTypeCount)
        {
            Report("VEL3006", call.Span, $"Factory '{factory}' expects exactly {expectedTypeCount} type argument(s).", isOption ? $"Use '{factory}<ValueType>(...)'." : $"Use '{factory}<ValueType, ErrorType>(...)'.");
        }

        if (arguments.Length != expectedArgumentCount)
        {
            Report("VEL3006", call.Span, $"Factory '{factory}' expects exactly {expectedArgumentCount} value argument(s).");
        }

        var valueType = explicitTypes.Length > 0 ? explicitTypes[0] : VelaType.Unknown;
        var errorType = explicitTypes.Length > 1 ? explicitTypes[1] : VelaType.Unknown;
        if (arguments.Length > 0)
        {
            var expectedValueType = factory == "err" ? errorType : valueType;
            EnsureAssignable(expectedValueType, arguments[0].Type, call.Arguments[0].Span);
        }

        if (isOption)
        {
            var optionType = new VelaType("Option", [valueType]);
            return factory == "none"
                ? new ExpressionResult(optionType, $"Option.None<{CSharpType(valueType)}>()")
                : new ExpressionResult(optionType, $"Option.Some<{CSharpType(valueType)}>({(arguments.Length == 0 ? DefaultValue(valueType) : CoerceCode(valueType, arguments[0], call.Arguments[0].Expression))})");
        }

        var resultType = new VelaType("Result", [valueType, errorType]);
        if (factory == "err")
        {
            var errorCode = arguments.Length == 0 ? DefaultValue(errorType) : CoerceCode(errorType, arguments[0], call.Arguments[0].Expression);
            return new ExpressionResult(resultType, $"Result.Fail<{CSharpType(valueType)}, {CSharpType(errorType)}>({errorCode})");
        }

        var valueCode = arguments.Length == 0 ? DefaultValue(valueType) : CoerceCode(valueType, arguments[0], call.Arguments[0].Expression);
        return new ExpressionResult(resultType, $"Result.Ok<{CSharpType(valueType)}, {CSharpType(errorType)}>({valueCode})");
    }

    private ExpressionResult EmitMemberMethodCall(CallExpressionSyntax call, MemberAccessExpressionSyntax member, Scope scope)
    {
        if (ResolveModule(member.Receiver, scope) is { } module)
        {
            var values = call.Arguments.Select(argument => EmitExpression(argument.Expression, scope)).ToArray();
            var types = call.TypeArguments.Select(type => ResolveType(type, CurrentGenericNames, type.Span)).ToArray();
            var key = VelaModuleIndex.Key(module, member.Member.Text);
            if (member.Member.Text != "main" && _functions.TryGetValue(key, out var function))
            {
                _modules.CheckFunction(member.Member, key);
                ReferenceTopLevel(member.Member, key);
                return EmitFunctionCall(call, function, values, types);
            }

            if (_modules.TypeKey(module, member.Member) is { } typeKey
                && EmitConstruction(call, member.Member, typeKey, values, types) is { } constructed)
            {
                return constructed;
            }

            Report("VEL3044", member.Member.Span, $"Module '{module}' has no callable function or type '{member.Member.Text}'.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        if (member.Receiver is NameExpressionSyntax { Identifier.Text: var coreAlias } && _coreModuleAliases.TryGetValue(coreAlias, out var coreModule))
        {
            return EmitCoreModuleCall(call, member, coreModule, scope);
        }

        if (member.Receiver is NameExpressionSyntax { Identifier.Text: var alias } && _importsByAlias.TryGetValue(alias, out var importItem))
        {
            return EmitImportedFunctionCall(call, member, importItem, scope);
        }

        if (member.Receiver is NameExpressionSyntax { Identifier.Text: var sourceAlias } && _sourcePackageAliases.TryGetValue(sourceAlias, out var sourcePackage))
        {
            return EmitSourcePackageFunctionCall(call, member, sourcePackage, scope);
        }

        if (!(member.Receiver is NameExpressionSyntax { Identifier.Text: var local } && scope.TryLookup(local, out _))
            && ResolveEnum(member.Receiver, scope, out var enumName) is { IsAlgebraic: true } algebraic)
        {
            return EmitVariantConstruction(call, enumName, member.Member, algebraic, scope);
        }

        var receiver = EmitExpression(member.Receiver, scope);
        if (_records.TryGetValue(receiver.Type.Name, out var record))
        {
            var method = record.Syntax.Members.OfType<RecordMethodSyntax>()
                .Select(static candidate => candidate.Function)
                .FirstOrDefault(candidate => candidate.Identifier.Text == member.Member.Text);
            return EmitInstanceCall(call, receiver, record.GenericNames, method, member.Member, scope);
        }

        if (_objects.TryGetValue(receiver.Type.Name, out var objectSymbol))
        {
            return objectSymbol.Syntax.Kind == ObjectDeclarationKind.Interface
                ? EmitInterfaceMethodCall(call, receiver, objectSymbol, receiver.Type, member.Member, scope)
                : EmitObjectMethodCall(call, receiver, objectSymbol, member.Member, scope);
        }

        if (IsGenericParameter(receiver.Type) && _genericContext[receiver.Type.Name] is { Kind: ConstraintKind.Interface } constraint)
        {
            // A constrained call on a type parameter: no boxing for struct arguments.
            return EmitInterfaceMethodCall(call, receiver, constraint.Interface!, constraint.InterfaceType!, member.Member, scope);
        }

        return EmitCollectionMethodCall(call, member, scope, receiver);
    }

    /// <summary>Emits <c>Enum.Variant(arguments)</c> as a call to the variant's static factory (no allocation).</summary>
    private ExpressionResult EmitVariantConstruction(CallExpressionSyntax call, SyntaxToken enumName, SyntaxToken variantName, EnumSymbol symbol, Scope scope)
    {
        ReferenceType(enumName, symbol.Key);
        ReferenceMember(variantName, symbol.Key);
        var arguments = call.Arguments.Select(argument => EmitExpression(argument.Expression, scope)).ToArray();
        var type = symbol.ToType();
        var layout = GetAlgebraicLayout(symbol);
        if (!layout.Variants.TryGetValue(variantName.Text, out var variant))
        {
            Report("VEL3009", variantName.Span, $"Enum '{enumName.Text}' has no variant '{variantName.Text}'.", "Use one of the declared variants.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var target = $"{EscapeIdentifier(symbol.Key)}.{EscapeIdentifier(variantName.Text)}";
        if (variant.Fields.Count == 0)
        {
            Report("VEL3006", call.Span, $"Variant '{enumName.Text}.{variantName.Text}' carries no data.", $"Write '{enumName.Text}.{variantName.Text}' without parentheses.");
            return new ExpressionResult(type, target);
        }

        if (call.TypeArguments.Count != 0)
        {
            Report("VEL3006", call.Span, "Enum variants do not accept type arguments.");
        }

        var bound = BindCallArguments(call, variant.Fields, arguments, CurrentGenericNames, $"variant '{enumName.Text}.{variantName.Text}'");
        for (var index = 0; index < bound.Values.Length; index++)
        {
            EnsureAssignable(variant.FieldTypes[index], bound.Values[index].Type, bound.Sources[index].Span);
        }

        var argumentCodes = bound.EmissionOrder.Select(index =>
        {
            var code = CoerceCode(variant.FieldTypes[index], bound.Values[index], bound.Sources[index]);
            return bound.UseNamedEmission ? $"{EscapeIdentifier(variant.Fields[index].Identifier.Text)}: {code}" : code;
        });
        return WrapBoundCall(type, $"{target}({string.Join(", ", argumentCodes)})", bound);
    }

    /// <summary>Plans the storage of an algebraic enum once, sharing field slots by C# type across variants.</summary>
    private AlgebraicLayout GetAlgebraicLayout(EnumSymbol symbol)
    {
        if (symbol.Layout is not null)
        {
            return symbol.Layout;
        }

        var layout = new AlgebraicLayout();
        symbol.Layout = layout;
        var slotsByType = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var member in symbol.Syntax.Members)
        {
            var fields = member.Fields ?? [];
            var types = new VelaType[fields.Count];
            var names = new string[fields.Count];
            used.Clear();
            for (var index = 0; index < fields.Count; index++)
            {
                types[index] = ResolveType(fields[index].Type, CurrentGenericNames, fields[index].Type.Span);
                var csharpType = CSharpType(types[index]);
                var ordinal = used.GetValueOrDefault(csharpType);
                used[csharpType] = ordinal + 1;
                if (!slotsByType.TryGetValue(csharpType, out var slots))
                {
                    slots = [];
                    slotsByType[csharpType] = slots;
                }

                if (ordinal == slots.Count)
                {
                    var slotName = "__velaSlot" + layout.Slots.Count.ToString(CultureInfo.InvariantCulture);
                    slots.Add(slotName);
                    layout.Slots.Add((csharpType, slotName));
                }

                names[index] = slots[ordinal];
            }

            layout.Variants[member.Identifier.Text] = new AlgebraicVariant(member, types, names);
        }

        foreach (var variant in layout.Variants.Values)
        {
            for (var index = 0; index < variant.FieldTypes.Length; index++)
            {
                if (ContainsByValue(variant.FieldTypes[index], symbol.Key, []))
                {
                    Report(
                        "VEL3036",
                        variant.Fields[index].Type.Span,
                        $"Variant '{symbol.Syntax.Identifier.Text}.{variant.Member.Identifier.Text}' contains '{symbol.Syntax.Identifier.Text}' by value, which would make it infinitely large.",
                        $"Store it through a reference, for example List<{symbol.Syntax.Identifier.Text}> or a class field.");
                }
            }
        }

        return layout;
    }

    /// <summary>Returns whether <paramref name="type"/> embeds <paramref name="target"/> without a reference in between.</summary>
    private bool ContainsByValue(VelaType type, string target, HashSet<string> visited)
    {
        if (string.Equals(type.Name, target, StringComparison.Ordinal))
        {
            return true;
        }

        if (!visited.Add(type.ToString()))
        {
            return false;
        }

        if (type.Name is "Option" or "Result" or "Tuple")
        {
            return type.TypeArguments.Any(argument => ContainsByValue(argument, target, visited));
        }

        if (_enums.TryGetValue(type.Name, out var other) && other.IsAlgebraic)
        {
            return other.Syntax.Members
                .SelectMany(static member => member.Fields ?? [])
                .Any(field => ContainsByValue(ResolveType(field.Type, CurrentGenericNames, field.Type.Span), target, visited));
        }

        if (_objects.TryGetValue(type.Name, out var objectSymbol) && objectSymbol.Syntax.Kind == ObjectDeclarationKind.Struct)
        {
            return objectSymbol.Syntax.Members
                .OfType<ObjectFieldSyntax>()
                .Any(field => ContainsByValue(ResolveType(field.Type, objectSymbol.GenericNames, field.Type.Span), target, visited));
        }

        return false;
    }

    private ExpressionResult EmitSourcePackageFunctionCall(CallExpressionSyntax call, MemberAccessExpressionSyntax member, string packageName, Scope scope)
    {
        var arguments = call.Arguments.Select(argument => EmitExpression(argument.Expression, scope)).ToArray();
        var module = packageName[(packageName.LastIndexOf('.') + 1)..].Replace("-", "_", StringComparison.Ordinal);
        var functionName = module + "_" + member.Member.Text;
        if (_functions.TryGetValue(functionName, out var function))
        {
            _modules.CheckFunction(member.Member, functionName);
            return EmitFunctionCall(call, function, arguments, call.TypeArguments.Select(type => ResolveType(type, CurrentGenericNames, type.Span)).ToArray());
        }

        Report("VEL3005", member.Member.Span, $"Source package '{packageName}' does not export function '{member.Member.Text}'.", $"Declare 'fn {functionName}(...)' in package '{packageName}'.");
        return new ExpressionResult(VelaType.Unknown, $"{EscapeIdentifier(functionName)}({string.Join(", ", arguments.Select(static argument => argument.Code))})");
    }

    private ExpressionResult EmitObjectMethodCall(CallExpressionSyntax call, ExpressionResult receiver, ObjectSymbol objectSymbol, SyntaxToken member, Scope scope)
    {
        var method = objectSymbol.Syntax.Members.OfType<ObjectMethodSyntax>()
            .Select(static candidate => candidate.Function)
            .FirstOrDefault(candidate => candidate.Identifier.Text == member.Text);
        return EmitInstanceCall(call, receiver, objectSymbol.GenericNames, method, member, scope);
    }

    private ExpressionResult EmitInstanceCall(CallExpressionSyntax call, ExpressionResult receiver, string[] genericNames,
        FunctionDeclarationSyntax? method, SyntaxToken member, Scope scope)
    {
        if (call.TypeArguments.Count != 0)
        {
            Report("VEL3006", call.Span, "Object methods do not accept explicit type arguments in this compiler version.");
        }

        ReferenceMember(member, receiver.Type.Name);
        var arguments = call.Arguments.Select(argument => EmitExpression(argument.Expression, scope)).ToArray();
        if (method is null)
        {
            Report("VEL3009", member.Span, $"Type '{receiver.Type}' does not contain method '{member.Text}'.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        _modules.CheckMember(member, method.Visibility, receiver.Type, CurrentOwner);
        ReportAttributeUse(method.Attributes ?? [], member.Span, $"method '{receiver.Type.DisplayName}.{member.Text}'");

        var bound = BindCallArguments(call, method.Parameters, arguments, genericNames, $"method '{member.Text}'");
        arguments = bound.Values;
        var substitutions = CreateGenericSubstitutions(genericNames, receiver.Type.TypeArguments.ToArray());

        for (var index = 0; index < arguments.Length; index++)
        {
            var expected = ResolveType(method.Parameters[index].Type, genericNames, method.Parameters[index].Type.Span).Substitute(substitutions);
            EnsureAssignable(expected, arguments[index].Type, bound.Sources[index].Span);
        }

        var returnType = ResolveType(method.ReturnType, genericNames, method.Identifier.Span, VelaType.Unit, allowVoid: true).Substitute(substitutions);
        var callableReturnType = method.AsyncKeyword is null ? returnType : new VelaType("Future", [returnType]);
        CallEvaluationStep? receiverStep = null;
        var receiverCode = receiver.Code;
        if (bound.EvaluationSteps.Length > 0)
        {
            receiverCode = NextCallArgumentTemporary();
            receiverStep = new CallEvaluationStep(receiverCode, receiver.Code);
        }

        var argumentCodes = bound.EmissionOrder.Select(index =>
        {
            var expected = ResolveType(method.Parameters[index].Type, genericNames, method.Parameters[index].Type.Span).Substitute(substitutions);
            var code = CoerceCode(expected, arguments[index], bound.Sources[index]);
            return bound.UseNamedEmission ? $"{EscapeIdentifier(method.Parameters[index].Identifier.Text)}: {code}" : code;
        });
        var code = $"{receiverCode}.{EscapeIdentifier(member.Text)}({string.Join(", ", argumentCodes)})";
        return WrapBoundCall(callableReturnType, code, bound, receiverStep);
    }

    private ExpressionResult EmitInterfaceMethodCall(CallExpressionSyntax call, ExpressionResult receiver, ObjectSymbol interfaceSymbol, VelaType interfaceType, SyntaxToken member, Scope scope)
    {
        var method = interfaceSymbol.Syntax.Members.OfType<InterfaceMethodSyntax>().FirstOrDefault(candidate => candidate.Identifier.Text == member.Text);
        ReferenceMember(member, interfaceSymbol.Key);
        var arguments = call.Arguments.Select(argument => EmitExpression(argument.Expression, scope)).ToArray();
        if (method is null)
        {
            Report("VEL3009", member.Span, $"Interface '{interfaceType}' does not declare method '{member.Text}'.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        ReportAttributeUse(method.Attributes ?? [], member.Span, $"method '{interfaceSymbol.DisplayName}.{member.Text}'");
        var bound = BindCallArguments(call, method.Parameters, arguments, interfaceSymbol.GenericNames, $"method '{member.Text}'");
        var substitutions = CreateGenericSubstitutions(interfaceSymbol.GenericNames, interfaceType.TypeArguments.ToArray());
        var expectedTypes = method.Parameters
            .Select(parameter => ResolveType(parameter.Type, interfaceSymbol.GenericNames, parameter.Type.Span).Substitute(substitutions))
            .ToArray();
        for (var index = 0; index < bound.Values.Length; index++)
        {
            EnsureAssignable(expectedTypes[index], bound.Values[index].Type, bound.Sources[index].Span);
        }

        var returnType = ResolveType(method.ReturnType, interfaceSymbol.GenericNames, method.Identifier.Span, VelaType.Unit, allowVoid: true).Substitute(substitutions);
        var callableReturnType = method.AsyncKeyword is null ? returnType : new VelaType("Future", [returnType]);
        CallEvaluationStep? receiverStep = null;
        var receiverCode = receiver.Code;
        if (bound.EvaluationSteps.Length > 0)
        {
            receiverCode = NextCallArgumentTemporary();
            receiverStep = new CallEvaluationStep(receiverCode, receiver.Code);
        }

        var argumentCodes = bound.EmissionOrder.Select(index =>
        {
            var code = CoerceCode(expectedTypes[index], bound.Values[index], bound.Sources[index]);
            return bound.UseNamedEmission ? $"{EscapeIdentifier(method.Parameters[index].Identifier.Text)}: {code}" : code;
        });
        return WrapBoundCall(callableReturnType, $"{receiverCode}.{EscapeIdentifier(member.Text)}({string.Join(", ", argumentCodes)})", bound, receiverStep);
    }

    private BoundCallArguments BindCallArguments(
        CallExpressionSyntax call,
        IReadOnlyList<ParameterSyntax> parameters,
        ExpressionResult[] suppliedValues,
        IReadOnlyCollection<string> genericNames,
        string callableDisplay)
    {
        var values = new ExpressionResult?[parameters.Count];
        var sources = new SyntaxNode?[parameters.Count];
        var emissionOrder = new List<int>(parameters.Count);
        var evaluationSteps = new List<CallEvaluationStep>(parameters.Count);
        var nextPositional = 0;
        var useNamedEmission = call.Arguments.Any(static argument => argument.IsNamed);

        for (var sourceIndex = 0; sourceIndex < call.Arguments.Count; sourceIndex++)
        {
            var argument = call.Arguments[sourceIndex];
            var value = sourceIndex < suppliedValues.Length
                ? suppliedValues[sourceIndex]
                : new ExpressionResult(VelaType.Unknown, "default");
            int parameterIndex;
            if (argument.Name is null)
            {
                parameterIndex = nextPositional++;
                if (parameterIndex >= parameters.Count)
                {
                    Report("VEL3023", argument.Span, $"{callableDisplay} received too many positional arguments.", $"Pass at most {parameters.Count} argument(s).");
                    continue;
                }
            }
            else
            {
                parameterIndex = -1;
                for (var index = 0; index < parameters.Count; index++)
                {
                    if (string.Equals(parameters[index].Identifier.Text, argument.Name.Text, StringComparison.Ordinal))
                    {
                        parameterIndex = index;
                        break;
                    }
                }

                if (parameterIndex < 0)
                {
                    Report("VEL3023", argument.Name.Span, $"{callableDisplay} has no parameter named '{argument.Name.Text}'.", "Use one of the declared parameter names.");
                    continue;
                }

                _semantic?.AddReferenceToDeclaration(argument.Name.Span, parameters[parameterIndex].Identifier.Span);
            }

            if (values[parameterIndex] is not null)
            {
                Report("VEL3023", argument.Span, $"Parameter '{parameters[parameterIndex].Identifier.Text}' is supplied more than once to {callableDisplay}.", "Pass each parameter once, either positionally or by name.");
                continue;
            }

            values[parameterIndex] = value;
            sources[parameterIndex] = argument.Expression;
            emissionOrder.Add(parameterIndex);
        }

        var requiresEvaluationWrapper = parameters
            .Select((parameter, index) => (parameter, index))
            .Any(item => values[item.index] is null && item.parameter.DefaultValue is not null);
        if (requiresEvaluationWrapper)
        {
            foreach (var parameterIndex in emissionOrder)
            {
                var value = values[parameterIndex]!;
                var temporary = NextCallArgumentTemporary();
                evaluationSteps.Add(new CallEvaluationStep(temporary, value.Code));
                values[parameterIndex] = new ExpressionResult(value.Type, temporary);
            }
        }

        for (var index = 0; index < parameters.Count; index++)
        {
            if (values[index] is not null)
            {
                continue;
            }

            var parameter = parameters[index];
            useNamedEmission = true;
            if (parameter.DefaultValue is null)
            {
                var parameterType = ResolveType(parameter.Type, genericNames, parameter.Type.Span);
                Report("VEL3023", call.Span, $"Required parameter '{parameter.Identifier.Text}' is missing for {callableDisplay}.", $"Supply '{parameter.Identifier.Text}' with a value of type {parameterType}.");
                values[index] = new ExpressionResult(parameterType, DefaultValue(parameterType));
                sources[index] = call;
                emissionOrder.Add(index);
                continue;
            }

            var defaultScope = new Scope(null);
            for (var previous = 0; previous < index; previous++)
            {
                if (values[previous] is null)
                {
                    continue;
                }

                var previousType = ResolveType(parameters[previous].Type, genericNames, parameters[previous].Type.Span);
                AddVariable(defaultScope, parameters[previous].Identifier.Text, new VariableSymbol(previousType, false, values[previous]!.Code), parameters[previous].Identifier.Span, BindingKind.Synthetic);
            }

            values[index] = EmitExpression(parameter.DefaultValue, defaultScope);
            if (requiresEvaluationWrapper)
            {
                var value = values[index]!;
                var temporary = NextCallArgumentTemporary();
                evaluationSteps.Add(new CallEvaluationStep(temporary, value.Code));
                values[index] = new ExpressionResult(value.Type, temporary);
            }
            sources[index] = parameter.DefaultValue;
            emissionOrder.Add(index);
        }

        return new BoundCallArguments(
            values.Select(static value => value!).ToArray(),
            sources.Select(static source => source!).ToArray(),
            emissionOrder.ToArray(),
            useNamedEmission,
            evaluationSteps.ToArray());
    }

    private ExpressionResult EmitFunctionCall(CallExpressionSyntax call, FunctionSymbol function, ExpressionResult[] arguments, VelaType[] explicitTypes)
    {
        if (Intermediate.IsRecording)
        {
            Intermediate.Instruction(call).CallTarget = function.Syntax;
        }

        ReportAttributeUse(function.Syntax.Attributes ?? [], call.Callee.Span, $"function '{function.Syntax.Identifier.Text}'");
        var bound = BindCallArguments(call, function.Syntax.Parameters, arguments, function.GenericNames, $"function '{function.Syntax.Identifier.Text}'");
        arguments = bound.Values;

        var substitutions = CreateGenericSubstitutions(function.GenericNames, explicitTypes);
        if (explicitTypes.Length > 0 && explicitTypes.Length != function.GenericNames.Length)
        {
            Report("VEL3006", call.Span, $"Function '{function.Syntax.Identifier.Text}' expects {function.GenericNames.Length} type argument(s), but received {explicitTypes.Length}.");
        }

        for (var index = 0; index < Math.Min(arguments.Length, function.Syntax.Parameters.Count); index++)
        {
            var expected = ResolveType(function.Syntax.Parameters[index].Type, function.GenericNames, function.Syntax.Parameters[index].Type.Span);
            InferGenericArguments(expected, arguments[index].Type, function.GenericNames, substitutions);
        }

        foreach (var genericName in function.GenericNames)
        {
            if (!substitutions.ContainsKey(genericName))
            {
                Report("VEL3006", call.Span, $"Cannot infer generic type parameter '{genericName}' for function '{function.Syntax.Identifier.Text}'.", "Supply an explicit type argument.");
                substitutions[genericName] = VelaType.Unknown;
            }
        }

        ValidateConstraintArguments(function.Syntax.GenericParameters, substitutions, call.Span);

        for (var index = 0; index < Math.Min(arguments.Length, function.Syntax.Parameters.Count); index++)
        {
            var expected = ResolveType(function.Syntax.Parameters[index].Type, function.GenericNames, function.Syntax.Parameters[index].Type.Span).Substitute(substitutions);
            EnsureAssignable(expected, arguments[index].Type, bound.Sources[index].Span);
        }

        var returnType = ResolveType(function.Syntax.ReturnType, function.GenericNames, function.Syntax.Identifier.Span, defaultType: VelaType.Unit, allowVoid: true).Substitute(substitutions);
        var callableReturnType = function.Syntax.AsyncKeyword is null ? returnType : new VelaType("Future", [returnType]);
        var typeArguments = explicitTypes.Length > 0
            ? $"<{string.Join(", ", explicitTypes.Select(CSharpType))}>"
            : string.Empty;
        var argumentCodes = bound.EmissionOrder.Select(index =>
        {
            var argument = arguments[index];
            var expected = ResolveType(function.Syntax.Parameters[index].Type, function.GenericNames, function.Syntax.Parameters[index].Type.Span).Substitute(substitutions);
            var code = CoerceCode(expected, argument, bound.Sources[index]);
            return bound.UseNamedEmission ? $"{EscapeIdentifier(function.Syntax.Parameters[index].Identifier.Text)}: {code}" : code;
        });
        var qualifier = CurrentOwner is null ? string.Empty : "Program.";
        var target = ReferenceEquals(function.Syntax, _unrolled) ? SelfCallPlaceholder : EscapeIdentifier(_modules.FunctionKey(function.Syntax.Identifier));
        var code = $"{qualifier}{target}{typeArguments}({string.Join(", ", argumentCodes)})";
        return WrapBoundCall(callableReturnType, code, bound);
    }

    private ExpressionResult EmitRecordConstruction(CallExpressionSyntax call, RecordSymbol record, ExpressionResult[] arguments, VelaType[] explicitTypes)
    {
        ReportAttributeUse(record.Syntax.Attributes ?? [], call.Callee.Span, $"record '{record.Syntax.Identifier.Text}'");
        var fields = record.Syntax.Members.OfType<RecordFieldSyntax>().ToArray();
        var parameters = fields.Select(static field => new ParameterSyntax(field.Identifier, field.ColonToken, field.Type)).ToArray();
        var bound = BindCallArguments(call, parameters, arguments, record.GenericNames, $"record '{record.Syntax.Identifier.Text}'");
        arguments = bound.Values;

        var substitutions = CreateGenericSubstitutions(record.GenericNames, explicitTypes);
        for (var index = 0; index < Math.Min(arguments.Length, fields.Length); index++)
        {
            var expected = ResolveType(fields[index].Type, record.GenericNames, fields[index].Type.Span);
            InferGenericArguments(expected, arguments[index].Type, record.GenericNames, substitutions);
        }

        foreach (var genericName in record.GenericNames)
        {
            if (!substitutions.ContainsKey(genericName))
            {
                Report("VEL3006", call.Span, $"Cannot infer generic type parameter '{genericName}' for record '{record.Syntax.Identifier.Text}'.", "Supply an explicit type argument.");
                substitutions[genericName] = VelaType.Unknown;
            }
        }

        ValidateConstraintArguments(record.Syntax.GenericParameters, substitutions, call.Span);

        for (var index = 0; index < Math.Min(arguments.Length, fields.Length); index++)
        {
            var expected = ResolveType(fields[index].Type, record.GenericNames, fields[index].Type.Span).Substitute(substitutions);
            EnsureAssignable(expected, arguments[index].Type, bound.Sources[index].Span);
        }

        var constructedType = record.ToType(record.GenericNames.Select(name => substitutions.TryGetValue(name, out var type) ? type : VelaType.Unknown).ToArray());
        var typeArguments = constructedType.TypeArguments.Count == 0 ? string.Empty : $"<{string.Join(", ", constructedType.TypeArguments.Select(CSharpType))}>";
        var argumentCodes = bound.EmissionOrder.Select(index =>
        {
            var argument = arguments[index];
            var expected = ResolveType(fields[index].Type, record.GenericNames, fields[index].Type.Span).Substitute(substitutions);
            var code = CoerceCode(expected, argument, bound.Sources[index]);
            return bound.UseNamedEmission ? $"{EscapeIdentifier(fields[index].Identifier.Text)}: {code}" : code;
        });
        var code = $"new {EscapeIdentifier(record.Key)}{typeArguments}({string.Join(", ", argumentCodes)})";
        return WrapBoundCall(constructedType, code, bound);
    }

    private ExpressionResult EmitObjectConstruction(CallExpressionSyntax call, ObjectSymbol symbol, ExpressionResult[] arguments, VelaType[] explicitTypes)
    {
        ReportAttributeUse(symbol.Syntax.Attributes ?? [], call.Callee.Span, $"{symbol.Syntax.Kind.ToString().ToLowerInvariant()} '{symbol.Syntax.Identifier.Text}'");
        var fields = symbol.Syntax.Members.OfType<ObjectFieldSyntax>().ToArray();
        IReadOnlyList<ParameterSyntax> parameters = symbol.Syntax.Kind == ObjectDeclarationKind.Class
            ? symbol.Syntax.ConstructorParameters
            : fields.Select(static field => new ParameterSyntax(field.Identifier, field.ColonToken, field.Type)).ToArray();
        var bound = BindCallArguments(call, parameters, arguments, symbol.GenericNames, $"{symbol.Syntax.Kind.ToString().ToLowerInvariant()} '{symbol.Syntax.Identifier.Text}'");
        arguments = bound.Values;

        var substitutions = CreateGenericSubstitutions(symbol.GenericNames, explicitTypes);
        for (var index = 0; index < arguments.Length; index++)
        {
            var expected = ResolveType(parameters[index].Type, symbol.GenericNames, parameters[index].Type.Span);
            InferGenericArguments(expected, arguments[index].Type, symbol.GenericNames, substitutions);
        }

        foreach (var genericName in symbol.GenericNames)
        {
            if (!substitutions.ContainsKey(genericName))
            {
                Report("VEL3006", call.Span, $"Cannot infer generic type parameter '{genericName}' for {symbol.Syntax.Kind} '{symbol.Syntax.Identifier.Text}'.", "Supply an explicit type argument.");
                substitutions[genericName] = VelaType.Unknown;
            }
        }

        ValidateConstraintArguments(symbol.Syntax.GenericParameters, substitutions, call.Span);

        for (var index = 0; index < arguments.Length; index++)
        {
            var expected = ResolveType(parameters[index].Type, symbol.GenericNames, parameters[index].Type.Span).Substitute(substitutions);
            EnsureAssignable(expected, arguments[index].Type, bound.Sources[index].Span);
        }

        var typeArguments = symbol.GenericNames.Select(name => substitutions.TryGetValue(name, out var type) ? type : VelaType.Unknown).ToArray();
        var constructedType = symbol.ToType(typeArguments);
        var genericSuffix = typeArguments.Length == 0 ? string.Empty : $"<{string.Join(", ", typeArguments.Select(CSharpType))}>";
        var argumentCodes = bound.EmissionOrder.Select(index =>
        {
            var argument = arguments[index];
            var expected = ResolveType(parameters[index].Type, symbol.GenericNames, parameters[index].Type.Span).Substitute(substitutions);
            var code = CoerceCode(expected, argument, bound.Sources[index]);
            return bound.UseNamedEmission ? $"{EscapeIdentifier(parameters[index].Identifier.Text)}: {code}" : code;
        });
        var code = $"new {EscapeIdentifier(symbol.Key)}{genericSuffix}({string.Join(", ", argumentCodes)})";
        return WrapBoundCall(constructedType, code, bound);
    }

    private static ExpressionResult WrapBoundCall(
        VelaType resultType,
        string callCode,
        BoundCallArguments bound,
        CallEvaluationStep? prefix = null)
    {
        if (bound.EvaluationSteps.Length == 0)
        {
            return new ExpressionResult(resultType, callCode);
        }

        var steps = prefix is null ? bound.EvaluationSteps : [prefix, .. bound.EvaluationSteps];
        var declarations = string.Join(" ", steps.Select(static step => $"var {step.Name} = {step.Code};"));
        var code = resultType.IsSameAs(VelaType.Unit)
            ? $"((Action)(() => {{ {declarations} {callCode}; }}))()"
            : $"((Func<{CSharpType(resultType)}>)(() => {{ {declarations} return {callCode}; }}))()";
        return new ExpressionResult(resultType, code);
    }

    private string NextCallArgumentTemporary() => "__velaCallArg" + (_callArgumentIdentifier++).ToString(CultureInfo.InvariantCulture);


    /// <summary>
    /// Emits a C# interpolated string formatted with the invariant culture. The interpolated string handler
    /// formats into a pooled buffer without boxing value types, so the only allocation is the resulting string,
    /// and output does not depend on the machine's culture.
    /// </summary>
    private ExpressionResult EmitInterpolatedString(InterpolatedStringExpressionSyntax interpolated, Scope scope)
    {
        var awaits = _awaits;
        var builder = new StringBuilder();
        for (var index = 0; index < interpolated.TextTokens.Count; index++)
        {
            AppendInterpolatedText(builder, interpolated.TextTokens[index].Value as string ?? string.Empty);
            if (index >= interpolated.Holes.Count)
            {
                continue;
            }

            var hole = EmitExpression(interpolated.Holes[index], scope);
            if (hole.Type.IsSameAs(VelaType.Unit))
            {
                Report("VEL3033", interpolated.Holes[index].Span, "A Void value cannot be interpolated.", "Interpolate an expression that produces a value.");
            }

            // Parentheses keep ':' and '?' in the hole from being read as a format specifier.
            builder.Append("{(").Append(hole.Code).Append(")}");
        }

        // The handler that avoids boxing lives on the stack, and C# cannot keep it while it waits.
        var format = _awaits == awaits
            ? "string.Create(global::System.Globalization.CultureInfo.InvariantCulture, $\""
            : "global::System.FormattableString.Invariant($\"";
        return new ExpressionResult(VelaType.Text, $"{format}{builder}\")");
    }

    private static void AppendInterpolatedText(StringBuilder builder, string text)
    {
        var quoted = QuoteString(text);
        foreach (var character in quoted.AsSpan(1, quoted.Length - 2))
        {
            _ = character switch
            {
                '{' => builder.Append("{{"),
                '}' => builder.Append("}}"),
                _ => builder.Append(character)
            };
        }
    }

    /// <summary>Computes a top-level constant once, on first use or up front, detecting cycles between constants.</summary>
    private ExpressionResult EvaluateConstant(ConstantSymbol constant)
    {
        if (constant.Value is not null)
        {
            return constant.Value;
        }

        if (constant.IsEvaluating)
        {
            Report("VEL3034", constant.Syntax.Identifier.Span, $"Constant '{constant.Syntax.Identifier.Text}' depends on itself.", "Break the cycle between the constant initializers.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        constant.IsEvaluating = true;
        try
        {
            // Constants see only other constants: an empty scope rejects references to runtime values.
            constant.Value = EvaluateConstantInitializer(constant.Syntax, new Scope(null));
            SetTopLevelType(_modules.ConstantKey(constant.Syntax.Identifier), constant.Value.Type);
            return constant.Value;
        }
        finally
        {
            constant.IsEvaluating = false;
        }
    }

    private ExpressionResult EvaluateConstantInitializer(ConstStatementSyntax constant, Scope scope)
    {
        var value = EmitExpression(constant.Initializer, scope);
        var type = constant.Type is null
            ? value.Type
            : ResolveType(constant.Type, CurrentGenericNames, constant.Type.Span);
        EnsureAssignable(type, value.Type, constant.Initializer.Span);

        string code;
        var isConstant = value.IsConstant;
        if (type.IsSameAs(value.Type) || value.Type.IsUnknown)
        {
            code = value.Code;
        }
        else if (value.IntConstant is int widened && TryFormatWidenedConstant(type, widened, out var literal))
        {
            code = literal;
        }
        else
        {
            code = CoerceCode(type, value, constant.Initializer);
            isConstant = false;
        }

        if (!isConstant && !value.Type.IsUnknown)
        {
            Report("VEL3034", constant.Initializer.Span, $"Constant '{constant.Identifier.Text}' must be initialized with a compile-time constant.", "Use literals, other constants, Int arithmetic, string concatenation, or logical operators.");
        }

        return new ExpressionResult(type, code, type.IsSameAs(VelaType.Int) ? value.IntConstant : null, IsConstant: true);
    }

    private void EmitLocalConstant(ConstStatementSyntax constant, Scope scope)
    {
        var value = EvaluateConstantInitializer(constant, scope);
        AddVariable(scope, constant.Identifier.Text, new VariableSymbol(value.Type, false, value.Code, value.IntConstant, IsConstant: true), constant.Identifier.Span, BindingKind.Constant);
    }

    private ExpressionResult ReportRangeOutsideFor(RangeExpressionSyntax range)
    {
        Report("VEL3032", range.Span, "A range is only valid as the collection of a for loop.", "Write 'for value in start..end { ... }'.");
        return new ExpressionResult(VelaType.Unknown, "default");
    }

    private ExpressionResult UnsupportedExpression(ExpressionSyntax expression)
    {
        Report("VEL3013", expression.Span, "Unsupported expression.");
        return new ExpressionResult(VelaType.Unknown, "default");
    }

    private VelaType ResolveType(
        TypeSyntax? syntax,
        IReadOnlyCollection<string> genericNames,
        TextSpan span,
        VelaType? defaultType = null,
        bool allowVoid = false)
    {
        if (syntax is null)
        {
            return defaultType ?? VelaType.Unknown;
        }

        if (syntax is TupleTypeSyntax tuple)
        {
            var tupleElements = tuple.Elements.Select(element => ResolveType(element, genericNames, element.Span)).ToArray();
            return new VelaType("Tuple", tupleElements);
        }

        if (syntax is FunctionTypeSyntax functionType)
        {
            var parameterTypes = functionType.ParameterTypes
                .Select(parameter => ResolveType(parameter, genericNames, parameter.Span))
                .ToArray();
            var returnType = ResolveType(functionType.ReturnType, genericNames, functionType.ReturnType.Span, allowVoid: true);
            return CreateFunctionType(parameterTypes, returnType);
        }

        if (syntax is not NamedTypeSyntax named)
        {
            Report("VEL3013", syntax.Span, "Unsupported type syntax.");
            return VelaType.Unknown;
        }

        var arguments = named.TypeArguments.Select(argument => ResolveType(argument, genericNames, argument.Span)).ToArray();
        var type = named.Qualifier is not null ? ResolveQualifiedType(named, arguments) : named.Identifier.Text switch
        {
            _ when _modules.ShadowingTypeKey(named.Identifier) is { } own && !genericNames.Contains(named.Identifier.Text) =>
                ResolveDeclaredType(named, own, arguments) ?? ReportUnknownType(named),
            "Void" or "Unit" when allowVoid => VelaType.Unit,
            "Void" or "Unit" => ReportVoidValueType(named),
            "List" or "Vector" => new VelaType("List", arguments),
            var name when VelaType.IsBuiltInGeneric(name) => WithModule(named, new VelaType(name, arguments)),
            var name when VelaType.TryGetBuiltIn(name, out var builtIn) => WithModule(named, builtIn),
            _ when RuntimeExceptionRanks.ContainsKey(named.Identifier.Text) && arguments.Length == 0 => new VelaType(named.Identifier.Text),
            _ when genericNames.Contains(named.Identifier.Text) && arguments.Length == 0 => new VelaType(named.Identifier.Text),
            _ => ResolveDeclaredType(named, _modules.TypeKey(named.Identifier), arguments) ?? ReportUnknownType(named)
        };

        ValidateTypeArgumentCount(type, named.Span, arguments.Length);
        if (named.QuestionToken is not null)
        {
            type = new VelaType("Option", [type]);
        }

        return type;
    }

    /// <summary>Reports a type whose runtime is part of the program only when some file includes its module.</summary>
    private VelaType WithModule(NamedTypeSyntax named, VelaType type)
    {
        var (module, isIncluded) = type.Name switch
        {
            "HttpServer" or "HttpRequest" or "HttpResponse" or "HttpStream" => ("vela.core.http", RequiresHttp),
            "GraphqlSchema" => ("vela.core.graphql", RequiresHttp),
            "GrpcServer" or "GrpcClient" or "GrpcCall" or "GrpcError" or "GrpcStream" => ("vela.core.grpc", RequiresGrpc),
            "View" or "AppContext" or "AppTest" or "AppResponse" => ("vela.core.app", RequiresApp),
            "SqliteDatabase" => ("vela.core.sqlite", RequiresSqlite),
            "PostgresDatabase" => ("vela.core.postgres", RequiresPostgres),
            "DuckDatabase" => ("vela.core.duckdb", RequiresDuckDb),
            "GuiForm" or "GuiControl" => ("vela.core.gui", RequiresGui),
            _ => ("", true)
        };
        if (!isIncluded)
        {
            Report("VEL3001", named.Span, $"The type '{type.Name}' belongs to '{module}', which the program does not include.", $"Add 'include {module};'.");
        }

        return type;
    }

    private VelaType ReportVoidValueType(NamedTypeSyntax named)
    {
        Report("VEL3020", named.Span, "Void is return-only and cannot be used as a value type.", "Use Void only after '->' on a function or method declaration.");
        return VelaType.Unknown;
    }

    private VelaType ReportUnknownType(NamedTypeSyntax named)
    {
        Report("VEL3001", named.Span, $"Unknown type '{named.Identifier.Text}'.", "Use a built-in type, a generic parameter, or a declared record.");
        return VelaType.Unknown;
    }

    private void ValidateTypeArgumentCount(VelaType type, TextSpan span, int actualCount)
    {
        int expected = type.Name switch
        {
            "List" or "Array" or "Option" or "Future" or "HashSet" or "Queue" or "Stack" or "RingBuffer" or "SortedSet" or "Deque" or "PriorityQueue" or "LinkedList" or "Channel" or "Trie" or "UnionFind" => 1,
            "Result" or "HashMap" or "SortedMap" or "OrderedMap" or "MultiMap" or "LruCache" or "GrpcStream" => 2,
            "View" => Math.Min(actualCount, 1),
            "AppContext" => 1,
            "AppTest" => 2,
            "BitSet" => 0,
            _ when _records.TryGetValue(type.Name, out var record) => record.GenericNames.Length,
            _ when _objects.TryGetValue(type.Name, out var objectDeclaration) => objectDeclaration.GenericNames.Length,
            _ when _enums.ContainsKey(type.Name) => 0,
            _ => 0
        };

        if (type.Name != "<unknown>" && actualCount != expected)
        {
            Report("VEL3006", span, $"Type '{type.DisplayName}' expects {expected} type argument(s), but received {actualCount}.");
        }
    }

    private IReadOnlyCollection<string> CurrentGenericNames => _genericContext.Keys;

    /// <summary>
    /// Resolves the constraints of a generic parameter list once: Comparable, Equatable, Numeric, or an interface.
    /// Unknown constraints are reported at the declaration.
    /// </summary>
    private Dictionary<string, GenericConstraint> GetConstraints(IReadOnlyList<GenericParameterSyntax> parameters)
    {
        if (_constraintCache.TryGetValue(parameters, out var cached))
        {
            return cached;
        }

        var constraints = new Dictionary<string, GenericConstraint>(StringComparer.Ordinal);
        _constraintCache[parameters] = constraints;
        foreach (var parameter in parameters)
        {
            constraints[parameter.Identifier.Text] = GenericConstraint.Unconstrained;
        }

        var names = constraints.Keys.Concat(_genericContext.Keys).ToArray();
        foreach (var parameter in parameters)
        {
            constraints[parameter.Identifier.Text] = parameter.Constraint switch
            {
                null => GenericConstraint.Unconstrained,
                NamedTypeSyntax { Qualifier: null, Identifier.Text: "Comparable", TypeArguments.Count: 0 } => new GenericConstraint(ConstraintKind.Comparable),
                NamedTypeSyntax { Qualifier: null, Identifier.Text: "Equatable", TypeArguments.Count: 0 } => new GenericConstraint(ConstraintKind.Equatable),
                NamedTypeSyntax { Qualifier: null, Identifier.Text: "Numeric", TypeArguments.Count: 0 } => new GenericConstraint(ConstraintKind.Numeric),
                NamedTypeSyntax named when _objects.TryGetValue(DeclaredTypeKey(named), out var candidate) && candidate.Syntax.Kind == ObjectDeclarationKind.Interface
                    => new GenericConstraint(ConstraintKind.Interface, candidate, ResolveType(named, names, named.Span)),
                var unknown => ReportUnknownConstraint(parameter, unknown)
            };
        }

        return constraints;
    }

    private GenericConstraint ReportUnknownConstraint(GenericParameterSyntax parameter, TypeSyntax constraint)
    {
        Report("VEL3010", constraint.Span, $"Unknown constraint '{DescribeSource(constraint)}' on '{parameter.Identifier.Text}'.", "Use Comparable, Equatable, Numeric, or an interface.");
        return GenericConstraint.Unconstrained;
    }

    /// <summary>Formats C# where clauses. Only Numeric (static operators) and interfaces need a C# constraint.</summary>
    private string FormatWhereClauses(IReadOnlyList<GenericParameterSyntax> parameters)
    {
        if (parameters.Count == 0)
        {
            return string.Empty;
        }

        var constraints = GetConstraints(parameters);
        var builder = new StringBuilder();
        foreach (var parameter in parameters)
        {
            var name = EscapeIdentifier(parameter.Identifier.Text);
            var constraint = constraints[parameter.Identifier.Text];
            _ = constraint.Kind switch
            {
                ConstraintKind.Numeric => builder.Append(" where ").Append(name).Append(" : global::System.Numerics.INumber<").Append(name).Append('>'),
                ConstraintKind.Interface => builder.Append(" where ").Append(name).Append(" : ").Append(CSharpType(constraint.InterfaceType!)),
                _ => builder
            };
        }

        return builder.ToString();
    }

    /// <summary>Makes the parameters of a generic declaration and their constraints visible while emitting it.</summary>
    private Dictionary<string, GenericConstraint> EnterGenericContext(IReadOnlyList<GenericParameterSyntax> parameters)
    {
        var previous = _genericContext;
        if (parameters.Count > 0)
        {
            var merged = new Dictionary<string, GenericConstraint>(previous, StringComparer.Ordinal);
            foreach (var (name, constraint) in GetConstraints(parameters))
            {
                merged[name] = constraint;
            }

            _genericContext = merged;
        }

        return previous;
    }

    private bool IsGenericParameter(VelaType type) => type.TypeArguments.Count == 0 && _genericContext.ContainsKey(type.Name);

    private bool IsNumericGeneric(VelaType type) => IsGenericParameter(type) && _genericContext[type.Name].Kind == ConstraintKind.Numeric;

    private void ValidateConstraintArguments(IReadOnlyList<GenericParameterSyntax> parameters, Dictionary<string, VelaType> substitutions, TextSpan span)
    {
        if (parameters.Count == 0)
        {
            return;
        }

        var constraints = GetConstraints(parameters);
        foreach (var parameter in parameters)
        {
            var constraint = constraints[parameter.Identifier.Text];
            if (substitutions.TryGetValue(parameter.Identifier.Text, out var argument) && !argument.IsUnknown && !Satisfies(argument, constraint))
            {
                Report(
                    "VEL3037",
                    span,
                    $"Type '{argument}' does not satisfy the '{DescribeConstraint(constraint)}' constraint of '{parameter.Identifier.Text}'.",
                    constraint.Kind == ConstraintKind.Interface ? $"Implement '{constraint.InterfaceType}' on '{argument}'." : "Pass a type that has the required capability.");
            }
        }
    }

    private static string DescribeConstraint(GenericConstraint constraint) => constraint.Kind switch
    {
        ConstraintKind.Interface => constraint.InterfaceType!.ToString(),
        _ => constraint.Kind.ToString()
    };

    private bool Satisfies(VelaType type, GenericConstraint constraint)
    {
        var inner = IsGenericParameter(type) ? _genericContext[type.Name] : null;
        return constraint.Kind switch
        {
            ConstraintKind.None => true,
            ConstraintKind.Numeric => type.IsNumeric || inner?.Kind == ConstraintKind.Numeric,
            ConstraintKind.Comparable => type.IsNumeric || type.Name is "Bool" or "Text"
                || (_enums.TryGetValue(type.Name, out var comparableEnum) && !comparableEnum.IsAlgebraic)
                || inner?.Kind is ConstraintKind.Comparable or ConstraintKind.Numeric,
            ConstraintKind.Equatable => type.IsNumeric || type.Name is "Bool" or "Text" or "Option" or "Result" or "Tuple"
                || _records.ContainsKey(type.Name)
                || _enums.ContainsKey(type.Name)
                || (_objects.TryGetValue(type.Name, out var equatableObject) && equatableObject.Syntax.Kind == ObjectDeclarationKind.Struct)
                || inner?.Kind is ConstraintKind.Equatable or ConstraintKind.Comparable or ConstraintKind.Numeric,
            ConstraintKind.Interface => type.IsSameAs(constraint.InterfaceType!) || ImplementsInterface(type, constraint.InterfaceType!),
            _ => false
        };
    }

    /// <summary>Returns whether <paramref name="type"/> implements the interface type <paramref name="interfaceType"/>.</summary>
    private bool ImplementsInterface(VelaType type, VelaType interfaceType)
    {
        if (IsGenericParameter(type))
        {
            var constraint = _genericContext[type.Name];
            return constraint.Kind == ConstraintKind.Interface && constraint.InterfaceType!.IsSameAs(interfaceType);
        }

        if (!_objects.TryGetValue(type.Name, out var symbol) || symbol.Syntax.Kind == ObjectDeclarationKind.Interface)
        {
            return false;
        }

        var substitutions = CreateGenericSubstitutions(symbol.GenericNames, type.TypeArguments.ToArray());
        foreach (var implemented in symbol.Syntax.ImplementedInterfaces)
        {
            if (ResolveType(implemented, symbol.GenericNames, implemented.Span).Substitute(substitutions).IsSameAs(interfaceType))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsInterfaceType(VelaType type) =>
        _objects.TryGetValue(type.Name, out var symbol) && symbol.Syntax.Kind == ObjectDeclarationKind.Interface;

    /// <summary>
    /// Operators on values of a type parameter: equality always (EqualityComparer, devirtualized for value types),
    /// ordering with Comparable or Numeric, arithmetic with Numeric (checked generic math). Numeric values of other
    /// types convert to the parameter type with overflow checks.
    /// </summary>
    private ExpressionResult EmitGenericBinary(BinaryExpressionSyntax binary, ExpressionResult left, ExpressionResult right, TokenKind operation)
    {
        var genericType = IsGenericParameter(left.Type) ? left.Type : right.Type;
        var constraint = _genericContext[genericType.Name];
        var leftCode = CoerceToGeneric(genericType, left, binary.Left);
        var rightCode = CoerceToGeneric(genericType, right, binary.Right);
        var text = binary.OperatorToken.Text;
        if (leftCode is null || rightCode is null)
        {
            Report("VEL3002", binary.Span, $"Operator '{text}' cannot be applied to {left.Type} and {right.Type}.", constraint.Kind == ConstraintKind.Numeric ? null : $"Constrain '{genericType}' as Numeric to mix it with numbers.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        switch (operation)
        {
            case TokenKind.EqualsEquals:
                return new ExpressionResult(VelaType.Bool, $"VelaCompare.Equal({leftCode}, {rightCode})");
            case TokenKind.BangEquals:
                return new ExpressionResult(VelaType.Bool, $"!VelaCompare.Equal({leftCode}, {rightCode})");
            case TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual:
                if (constraint.Kind == ConstraintKind.Numeric)
                {
                    return new ExpressionResult(VelaType.Bool, $"({leftCode} {text} {rightCode})");
                }

                if (constraint.Kind == ConstraintKind.Comparable)
                {
                    return new ExpressionResult(VelaType.Bool, $"(VelaCompare.Compare({leftCode}, {rightCode}) {text} 0)");
                }

                Report("VEL3002", binary.OperatorToken.Span, $"Operator '{text}' requires a Comparable or Numeric constraint on '{genericType}'.", $"Declare the parameter as '<{genericType}: Comparable>'.");
                return new ExpressionResult(VelaType.Bool, "false");
            case TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent when constraint.Kind == ConstraintKind.Numeric:
                var method = operation switch
                {
                    TokenKind.Plus => "Add",
                    TokenKind.Minus => "Subtract",
                    TokenKind.Star => "Multiply",
                    TokenKind.Slash => "Divide",
                    _ => "Remainder"
                };
                return new ExpressionResult(genericType, $"VelaNumeric.{method}({leftCode}, {rightCode}, {SourceLocationCode(binary.OperatorToken.Span)})");
            default:
                Report("VEL3002", binary.OperatorToken.Span, $"Operator '{text}' requires a Numeric constraint on '{genericType}'.", $"Declare the parameter as '<{genericType}: Numeric>'.");
                return new ExpressionResult(genericType, "default");
        }
    }

    private string? CoerceToGeneric(VelaType genericType, ExpressionResult value, SyntaxNode source)
    {
        if (value.Type.IsSameAs(genericType) || value.Type.IsUnknown)
        {
            return value.Code;
        }

        return IsNumericGeneric(genericType) && value.Type.IsNumeric
            ? $"VelaNumeric.ConvertTo<{EscapeIdentifier(genericType.Name)}, {CSharpType(value.Type)}>({value.Code}, {SourceLocationCode(source)})"
            : null;
    }

    private void ValidateParameterDefault(ParameterSyntax parameter, VelaType parameterType, Scope scope)
    {
        if (parameter.DefaultValue is null)
        {
            return;
        }

        var value = EmitExpression(parameter.DefaultValue, scope);
        EnsureAssignable(parameterType, value.Type, parameter.DefaultValue.Span);
    }

    private void ValidateAttributes(IReadOnlyList<AttributeSyntax> attributes, AttributeTarget target)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attribute in attributes)
        {
            if (!names.Add(attribute.Name.Text))
            {
                Report("VEL3026", attribute.Name.Span, $"Attribute '@{attribute.Name.Text}' cannot be applied more than once to the same declaration.", "Remove the duplicate attribute.");
                continue;
            }

            switch (attribute.Name.Text)
            {
                case "deprecated":
                    RequireAttributeStringArgument(attribute);
                    break;
                case "experimental":
                    RequireAttributeArgumentCount(attribute, 0);
                    break;
                case "since":
                    RequireAttributeStringArgument(attribute);
                    if (attribute.Arguments.Count == 1
                        && attribute.Arguments[0] is LiteralExpressionSyntax { LiteralToken.Value: string version }
                        && !Version.TryParse(version, out _))
                    {
                        Report("VEL3026", attribute.Arguments[0].Span, $"Attribute '@since' requires a valid version, but '{version}' is invalid.", "Use a version such as '0.2.0'.");
                    }

                    break;
                case "doc":
                    RequireAttributeArgumentCount(attribute, 1);
                    if (attribute.Arguments.Count == 1 && attribute.Arguments[0] is not NameExpressionSyntax { Identifier.Text: "hidden" })
                    {
                        Report("VEL3026", attribute.Arguments[0].Span, "Attribute '@doc' currently supports only the 'hidden' argument.", "Use '@doc(hidden)'.");
                    }

                    break;
                case "table" when target == AttributeTarget.Type:
                case "controller" when target == AttributeTarget.Type:
                case "role" when target == AttributeTarget.Method:
                    RequireAttributeStringArgument(attribute);
                    break;
                case "anonymous" when target == AttributeTarget.Method:
                    RequireAttributeArgumentCount(attribute, 0);
                    break;
                case "policy" when target == AttributeTarget.Method:
                    if (attribute.Arguments.Count == 0 || attribute.Arguments.Any(static a => a is not NameExpressionSyntax))
                    {
                        Report("VEL3026", attribute.Span, "@policy requires the names of one or more methods of the controller.", "Write '@policy(can_read)', without quotes.");
                    }

                    break;
                case "route" when target == AttributeTarget.Method:
                    RequireAttributeArgumentCount(attribute, 2);
                    if (attribute.Arguments.Any(a => a is not LiteralExpressionSyntax { LiteralToken.Value: string }))
                    {
                        Report("VEL3026", attribute.Span, "@route requires literal method and path strings.");
                    }

                    break;
                case "required" when target == AttributeTarget.Field:
                    RequireAttributeArgumentCount(attribute, 0);
                    break;
                case "max_length" when target == AttributeTarget.Field:
                    if (MaxLength(attribute) is null)
                    {
                        Report("VEL3026", attribute.Span, "@max_length requires one positive integer literal.");
                    }

                    break;
                case "number" when target is AttributeTarget.Field or AttributeTarget.Variant:
                    if (FieldNumber(attribute) is null)
                    {
                        Report("VEL3026", attribute.Span, "@number requires an integer literal from 1 to 536870911, except from 19000 to 19999.");
                    }

                    break;
                case "test":
                    RequireAttributeArgumentCount(attribute, 0);
                    if (target != AttributeTarget.Function)
                    {
                        Report("VEL3026", attribute.Span, "Attribute '@test' is valid only on top-level functions.", "Move the test into a top-level function.");
                    }

                    break;
                default:
                    Report("VEL3026", attribute.Name.Span, $"Unknown attribute '@{attribute.Name.Text}'.", "Use @deprecated, @experimental, @since, @doc(hidden), or @test.");
                    break;
            }

            if (attribute.Name.Text == "doc" && target == AttributeTarget.Local)
            {
                Report("VEL3026", attribute.Span, "Attribute '@doc' is not valid on a local declaration.");
            }
        }
    }

    private void ReportAttributeUse(IReadOnlyList<AttributeSyntax> attributes, TextSpan useSpan, string declaration)
    {
        foreach (var attribute in attributes)
        {
            switch (attribute.Name.Text)
            {
                case "deprecated":
                    var detail = attribute.Arguments.Count == 1
                        && attribute.Arguments[0] is LiteralExpressionSyntax { LiteralToken.Value: string message }
                            ? " " + message
                            : string.Empty;
                    _diagnostics.ReportWarning("VELW002", useSpan, $"Use of deprecated {declaration}.{detail}", "Migrate to the supported replacement described by the declaration.");
                    break;
                case "experimental":
                    _diagnostics.ReportWarning("VELW003", useSpan, $"Use of experimental {declaration}; its API may change.", "Pin the Vela version and review release notes before production use.");
                    break;
            }
        }
    }

    private void RequireAttributeStringArgument(AttributeSyntax attribute)
    {
        RequireAttributeArgumentCount(attribute, 1);
        if (attribute.Arguments.Count == 1 && attribute.Arguments[0] is not LiteralExpressionSyntax { LiteralToken.Kind: TokenKind.StringLiteral })
        {
            Report("VEL3026", attribute.Arguments[0].Span, $"Attribute '@{attribute.Name.Text}' requires one Text literal.", $"Use '@{attribute.Name.Text}(\"message\")'.");
        }
    }

    private void RequireAttributeArgumentCount(AttributeSyntax attribute, int expected)
    {
        if (attribute.Arguments.Count != expected)
        {
            Report("VEL3026", attribute.Span, $"Attribute '@{attribute.Name.Text}' expects {expected} argument(s), but received {attribute.Arguments.Count}.");
        }
    }

    private static string ConstructorCaptureName(string name) => "__velaCtor_" + name;

    private void InferGenericArguments(VelaType expected, VelaType actual, IReadOnlyCollection<string> genericNames, IDictionary<string, VelaType> substitutions)
    {
        if (genericNames.Contains(expected.Name) && expected.TypeArguments.Count == 0)
        {
            if (substitutions.TryGetValue(expected.Name, out var existing))
            {
                EnsureAssignable(existing, actual, default);
            }
            else
            {
                substitutions[expected.Name] = actual;
            }

            return;
        }

        if (expected.Name != actual.Name || expected.TypeArguments.Count != actual.TypeArguments.Count)
        {
            return;
        }

        for (var index = 0; index < expected.TypeArguments.Count; index++)
        {
            InferGenericArguments(expected.TypeArguments[index], actual.TypeArguments[index], genericNames, substitutions);
        }
    }

    private static Dictionary<string, VelaType> CreateGenericSubstitutions(string[] genericNames, VelaType[] explicitTypes)
    {
        var substitutions = new Dictionary<string, VelaType>(StringComparer.Ordinal);
        for (var index = 0; index < Math.Min(genericNames.Length, explicitTypes.Length); index++)
        {
            substitutions[genericNames[index]] = explicitTypes[index];
        }

        return substitutions;
    }

    private static bool TryGetNumericType(string name, out VelaType type)
    {
        type = name switch
        {
            "Int" => VelaType.Int,
            "UInt" => VelaType.UInt,
            "Long" => VelaType.Long,
            "Float" => VelaType.Float,
            "Double" => VelaType.Double,
            "Decimal" => VelaType.Decimal,
            _ => VelaType.Unknown
        };
        return !type.IsUnknown;
    }


    private VelaType GetNumericResultType(VelaType left, VelaType right, TextSpan span) =>
        NumericSemantics.Promote(_diagnostics, left, right, span);

    private string CoerceNumeric(VelaType targetType, ExpressionResult expression, SyntaxNode source) =>
        ConvertNumeric(targetType, expression, source).Code;

    /// <summary>Formats an Int constant as an exact literal of a wider numeric type.</summary>
    private static bool TryFormatWidenedConstant(VelaType targetType, int value, out string literal)
    {
        const int MaxExactFloatInteger = 1 << 24;
        var suffix = targetType.Name switch
        {
            "Long" => "L",
            "Double" => "d",
            "Decimal" => "m",
            "Float" when value is >= -MaxExactFloatInteger and <= MaxExactFloatInteger => "f",
            "UInt" when value >= 0 => "U",
            _ => null
        };

        if (suffix is null)
        {
            literal = string.Empty;
            return false;
        }

        var digits = value.ToString(CultureInfo.InvariantCulture) + suffix;
        literal = value < 0 ? $"({digits})" : digits;
        return true;
    }

    private string CoerceCode(VelaType expected, ExpressionResult actual, SyntaxNode source)
    {
        if (expected.IsOptional && actual.Type.IsSameAs(VelaType.Nil))
        {
            return "default";
        }

        if (expected.IsNumeric && actual.Type.IsNumeric && !expected.IsSameAs(actual.Type))
        {
            return CoerceNumeric(expected, actual, source);
        }

        if (IsNumericGeneric(expected) && actual.Type.IsNumeric)
        {
            return CoerceToGeneric(expected, actual, source) ?? actual.Code;
        }

        return actual.Code;
    }

    private string SourceLocationCode(SyntaxNode syntax) => SourceLocationCode(syntax.Span);

    private string SourceLocationCode(TextSpan span)
    {
        var location = _getLocation(span);
        return QuoteString($"{location.FilePath}:{location.Line}:{location.Column}");
    }

    private void EnsureAssignable(VelaType expected, VelaType actual, TextSpan span)
    {
        if (actual.IsSameAs(VelaType.TcpConnection) && expected.IsSameAs(VelaType.Any))
        {
            Report("VEL3010", span, "TcpConnection cannot be boxed as Any.", "Keep the connection in its explicit TcpConnection binding and close it with tcp.close.");
            return;
        }

        if (expected.IsUnknown || actual.IsUnknown || expected.IsSameAs(actual) || expected.IsSameAs(VelaType.Any) || IsViewWithoutActions(expected, actual) || (actual.IsSameAs(VelaType.Nil) && expected.IsOptional) || NumericSemantics.CanWiden(actual.Name, expected.Name))
        {
            return;
        }

        // A class, struct, or constrained type parameter converts implicitly to an interface it implements;
        // numbers convert (checked) to a Numeric type parameter.
        if ((IsInterfaceType(expected) && ImplementsInterface(actual, expected)) || (IsNumericGeneric(expected) && actual.IsNumeric))
        {
            return;
        }

        Report("VEL3002", span, $"Type mismatch: expected {expected}, found {actual}.", "Change the value or update the declared type.");
    }

    private void EnsureComparable(VelaType left, VelaType right, TextSpan span)
    {
        if (left.IsUnknown || right.IsUnknown || left.IsSameAs(right) || (left.IsNumeric && right.IsNumeric)
            || (left.IsSameAs(VelaType.Nil) && (right.IsOptional || right.IsSameAs(VelaType.Any)))
            || (right.IsSameAs(VelaType.Nil) && (left.IsOptional || left.IsSameAs(VelaType.Any))))
        {
            return;
        }

        Report("VEL3002", span, $"Values of type {left} and {right} cannot be compared.");
    }

    private void EnsureHashable(VelaType type, TextSpan span)
    {
        if (type.IsUnknown || type.Name is "Int" or "UInt" or "Long" or "Float" or "Double" or "Decimal" or "Bool" or "Text" or "Date" or "Uuid" or "Option" or "Result" || _records.ContainsKey(type.Name) || _enums.ContainsKey(type.Name) || _objects.TryGetValue(type.Name, out var objectSymbol) && objectSymbol.Syntax.Kind == ObjectDeclarationKind.Struct)
        {
            return;
        }

        Report("VEL3006", span, $"Type '{type}' cannot be used as a hash key.", "Use a primitive value, an immutable record, Option, or Result as the key.");
    }

    private void EnsureOrdered(VelaType type, TextSpan span)
    {
        if (type.IsUnknown || type.Name is "Int" or "UInt" or "Long" or "Float" or "Double" or "Decimal" or "Bool" or "Text")
        {
            return;
        }

        Report("VEL3006", span, $"Type '{type}' does not have a defined ordering.", "Use a numeric type, Bool, or Text for ordered collections.");
    }


    /// <summary>Declares a binding and returns the name of its C# variable.</summary>
    private string AddVariable(Scope scope, string name, VariableSymbol symbol, TextSpan span, BindingKind kind = BindingKind.Local, TextSpan? visibleIn = null)
    {
        symbol.Name = name;
        symbol.CSharpCode = symbol.Code ?? EscapeIdentifier(scope.ReserveCSharpName(name, kind == BindingKind.Local && _functions.ContainsKey(name)));
        symbol.Kind = kind;
        symbol.Declaration = span;
        if (_semantic is not null && kind != BindingKind.Synthetic)
        {
            var detail = kind switch
            {
                BindingKind.Parameter => $"{name}: {symbol.Type}",
                BindingKind.Constant => $"const {name}: {symbol.Type}",
                _ => $"{(symbol.Mutable ? "var" : "let")} {name}: {symbol.Type}"
            };
            symbol.Semantic = _semantic.Declare(new VelaSymbol(
                name,
                kind switch { BindingKind.Parameter => VelaSymbolKind.Parameter, BindingKind.Constant => VelaSymbolKind.Constant, _ => VelaSymbolKind.Local },
                symbol.Type,
                detail,
                span,
                Scope: visibleIn ?? _bindingScope));
        }

        if (!scope.TryAdd(name, symbol))
        {
            Report("VEL3000", span, $"Duplicate local binding '{name}'.", "Use a distinct name in this scope.");
        }

        return symbol.CSharpCode;
    }

    /// <summary>
    /// Warns about bindings of <paramref name="scope"/> that are never read (VELW005) or declared with
    /// <c>var</c> but never reassigned (VELW006). Names starting with '_' are intentionally unused.
    /// </summary>
    private void ReportUnusedBindings(Scope scope)
    {
        foreach (var variable in scope.Declared)
        {
            if (variable.Kind is not (BindingKind.Local or BindingKind.Constant) || variable.Name.StartsWith('_'))
            {
                continue;
            }

            if (!variable.IsRead)
            {
                _diagnostics.ReportWarning("VELW005", variable.Declaration, $"'{variable.Name}' is never used.", "Remove it, or prefix the name with '_' if it is intentionally unused.");
            }
            else if (variable.Mutable && !variable.IsAssigned)
            {
                _diagnostics.ReportWarning("VELW006", variable.Declaration, $"'{variable.Name}' is declared with 'var' but never reassigned.", "Declare it with 'let'.");
            }
        }
    }

    private void Reference(TextSpan span, VelaSymbol? symbol)
    {
        if (symbol is not null)
        {
            _semantic?.AddReference(span, symbol);
        }
    }

    private void SetTopLevelType(string name, VelaType type)
    {
        if (_semantic?.FindTopLevel(name) is { } symbol)
        {
            symbol.Type = type;
        }
    }

    private void SetMemberType(string container, string name, VelaType type)
    {
        if (_semantic?.FindMember(container, name) is { } symbol)
        {
            symbol.Type = type;
        }
    }

    private void ReferenceTopLevel(SyntaxToken name, string key)
    {
        if (_semantic?.FindTopLevel(key) is { } symbol)
        {
            _semantic.AddReference(name.Span, symbol);
        }
    }

    private void ReferenceMember(SyntaxToken member, string container)
    {
        if (_semantic?.FindMember(container, member.Text) is { } symbol)
        {
            _semantic.AddReference(member.Span, symbol);
        }
    }

    /// <summary>Returns declaration source text with whitespace runs collapsed, for tooling descriptions.</summary>
    private string DescribeSource(int start, int end)
    {
        var text = _source.Text.AsSpan(start, Math.Max(0, end - start));
        var builder = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    private string DescribeSource(SyntaxNode node) => DescribeSource(node.Span.Start, node.Span.End);

    /// <summary>Declares top-level types, functions, constants, and their members for tooling.</summary>
    private void DeclareTopLevelSymbols(CompilationUnitSyntax root)
    {
        if (_semantic is null)
        {
            return;
        }

        foreach (var member in root.Members)
        {
            switch (member)
            {
                case FunctionDeclarationSyntax function:
                    _semantic.Declare(new VelaSymbol(
                        function.Identifier.Text,
                        VelaSymbolKind.Function,
                        null,
                        DescribeFunction(function),
                        function.Identifier.Span,
                        Extent: function.Span,
                        Documentation: function.Documentation?.Text), _modules.FunctionKey(function.Identifier));
                    break;
                case RecordDeclarationSyntax record:
                    var recordType = DeclaredType(record.Identifier);
                    _semantic.Declare(new VelaSymbol(record.Identifier.Text, VelaSymbolKind.Record, recordType, "record " + record.Identifier.Text, record.Identifier.Span, Extent: record.Span, Documentation: record.Documentation?.Text), recordType.Name);
                    foreach (var field in record.Members.OfType<RecordFieldSyntax>())
                    {
                        _semantic.Declare(new VelaSymbol(field.Identifier.Text, VelaSymbolKind.Field, null, DescribeSource(field), field.Identifier.Span, recordType.Name, Extent: field.Span, Documentation: field.Documentation?.Text));
                    }

                    foreach (var method in record.Members.OfType<RecordMethodSyntax>())
                    {
                        _semantic.Declare(new VelaSymbol(method.Function.Identifier.Text, VelaSymbolKind.Method, null, DescribeFunction(method.Function), method.Function.Identifier.Span, recordType.Name, Extent: method.Span, Documentation: method.Function.Documentation?.Text));
                    }

                    break;
                case ObjectDeclarationSyntax declaration:
                    var kind = declaration.Kind switch
                    {
                        ObjectDeclarationKind.Class => VelaSymbolKind.Class,
                        ObjectDeclarationKind.Struct => VelaSymbolKind.Struct,
                        _ => VelaSymbolKind.Interface
                    };
                    var headerEnd = (declaration.ConstructorRightParenthesis ?? declaration.Identifier).Span.End;
                    var objectType = DeclaredType(declaration.Identifier);
                    _semantic.Declare(new VelaSymbol(declaration.Identifier.Text, kind, objectType, DescribeSource(declaration.Keyword.Span.Start, headerEnd), declaration.Identifier.Span, Extent: declaration.Span, Documentation: declaration.Documentation?.Text), objectType.Name);
                    foreach (var objectMember in declaration.Members)
                    {
                        switch (objectMember)
                        {
                            case ObjectFieldSyntax field:
                                _semantic.Declare(new VelaSymbol(field.Identifier.Text, VelaSymbolKind.Field, null, DescribeSource(field.Identifier.Span.Start, field.Type.Span.End), field.Identifier.Span, objectType.Name, Extent: field.Span, Documentation: field.Documentation?.Text));
                                break;
                            case ObjectMethodSyntax method:
                                _semantic.Declare(new VelaSymbol(method.Function.Identifier.Text, VelaSymbolKind.Method, null, DescribeFunction(method.Function), method.Function.Identifier.Span, objectType.Name, Extent: method.Span, Documentation: method.Function.Documentation?.Text));
                                break;
                            case InterfaceMethodSyntax method:
                                _semantic.Declare(new VelaSymbol(method.Identifier.Text, VelaSymbolKind.Method, null, DescribeSource(method.FnKeyword.Span.Start, (method.ReturnType?.Span ?? method.RightParenthesis.Span).End), method.Identifier.Span, objectType.Name, Extent: method.Span, Documentation: method.Documentation?.Text));
                                break;
                        }
                    }

                    break;
                case EnumDeclarationSyntax declaration:
                    var enumType = DeclaredType(declaration.Identifier);
                    _semantic.Declare(new VelaSymbol(declaration.Identifier.Text, VelaSymbolKind.Enum, enumType, "enum " + declaration.Identifier.Text, declaration.Identifier.Span, Extent: declaration.Span, Documentation: declaration.Documentation?.Text), enumType.Name);
                    foreach (var enumMember in declaration.Members)
                    {
                        _semantic.Declare(new VelaSymbol(enumMember.Identifier.Text, VelaSymbolKind.EnumMember, enumType, $"{declaration.Identifier.Text}.{DescribeSource(enumMember.Identifier.Span.Start, (enumMember.RightParenthesis ?? enumMember.Identifier).Span.End)}", enumMember.Identifier.Span, enumType.Name, Extent: enumMember.Span, Documentation: enumMember.Documentation?.Text));
                    }

                    break;
                case ConstStatementSyntax constant:
                    _semantic.Declare(new VelaSymbol(constant.Identifier.Text, VelaSymbolKind.Constant, null, DescribeSource(constant), constant.Identifier.Span, Extent: constant.Span, Documentation: constant.Documentation?.Text), _modules.ConstantKey(constant.Identifier));
                    break;
            }
        }
    }

    private string DescribeFunction(FunctionDeclarationSyntax function) =>
        DescribeSource(function.FnKeyword.Span.Start, (function.ReturnType?.Span ?? function.RightParenthesis.Span).End);

    /// <summary>Maps the next generated line to its source. Only the first directive of a declaration names the file.</summary>
    private void WriteLineDirective(SyntaxNode syntax)
    {
        var location = _getLocation(syntax.Span);
        if (string.Equals(location.FilePath, _lineFile, StringComparison.Ordinal))
        {
            _writer.WriteLineDirective(location.Line, null);
            return;
        }

        _lineFile = location.FilePath;
        _writer.WriteLineDirective(location.Line, location.FilePath.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal));
    }

    private static string CSharpType(VelaType type) => type.Name switch
    {
        "Int" => "int",
        "UInt" => "uint",
        "Long" => "long",
        "Float" => "float",
        "Double" => "double",
        "Decimal" => "decimal",
        "Bool" => "bool",
        "Text" => "string",
        "Date" => "global::System.DateOnly",
        "Uuid" => "global::System.Guid",
        "Bytes" => "global::System.ReadOnlyMemory<byte>",
        "ByteStream" => "global::System.IO.Stream",
        "DuckDatabase" => "global::Vela.DuckDb.VelaDuckDatabase",
        "Any" => "object",
        "TcpConnection" => "TcpConnection",
        "GuiForm" => "GuiForm",
        "GuiControl" => "GuiControl",
        "HttpServer" => "HttpServer",
        "GraphqlSchema" => "VelaGraphqlSchema",
        "GrpcServer" => "GrpcServer",
        "GrpcClient" => "GrpcClient",
        "GrpcCall" => "GrpcCall",
        "GrpcError" => "GrpcError",
        "GrpcStream" when type.TypeArguments.Count == 2 => $"GrpcStreamCall<{CSharpType(type.TypeArguments[0])}, {CSharpType(type.TypeArguments[1])}>",
        "View" => AppNamespace + "View",
        "AppResponse" => AppNamespace + "AppResponse",
        "AppContext" when type.TypeArguments.Count == 1 => $"{AppNamespace}AppScope<{CSharpType(type.TypeArguments[0])}>",
        "AppTest" when type.TypeArguments.Count == 2 => $"{AppNamespace}AppTest<{CSharpType(type.TypeArguments[0])}, {CSharpType(type.TypeArguments[1])}>",
        "SqliteDatabase" => "VelaSqliteDatabase",
        "PostgresDatabase" => "VelaPostgresDatabase",
        "Cancellation" => "VelaCancellation",
        "Mutex" => "VelaMutex",
        "RwLock" => "VelaRwLock",
        "TaskGroup" => "VelaTaskGroup",
        "HttpRequest" => "VelaHttpRequest",
        "HttpResponse" => "VelaHttpDetailedResponse",
        "HttpStream" => "VelaHttpResponseReader",
        "ProcessResult" => "VelaProcessResult",
        "ServiceCollection" => "VelaServiceCollection",
        "ServiceProvider" => "VelaServiceProvider",
        "ServiceScope" => "VelaServiceScope",
        "Fn" => VelaCallbackEmitter.CSharpDelegateType(type, CSharpType),
        "Tuple" => $"({string.Join(", ", type.TypeArguments.Select(CSharpType))})",
        "Unit" => "void",
        "Option" when type.TypeArguments.Count == 1 => $"Option<{CSharpType(type.TypeArguments[0])}>",
        "Result" when type.TypeArguments.Count == 2 => $"Result<{CSharpType(type.TypeArguments[0])}, {CSharpType(type.TypeArguments[1])}>",
        "Future" when type.TypeArguments.Count == 1 => CSharpTaskType(type.TypeArguments[0]),
        "List" when type.TypeArguments.Count == 1 => $"VelaVector<{CSharpType(type.TypeArguments[0])}>",
        "Array" when type.TypeArguments.Count == 1 => $"VelaArray<{CSharpType(type.TypeArguments[0])}>",
        "HashMap" when type.TypeArguments.Count == 2 => $"VelaHashMap<{CSharpType(type.TypeArguments[0])}, {CSharpType(type.TypeArguments[1])}>",
        "HashSet" when type.TypeArguments.Count == 1 => $"VelaHashSet<{CSharpType(type.TypeArguments[0])}>",
        "Queue" when type.TypeArguments.Count == 1 => $"VelaQueue<{CSharpType(type.TypeArguments[0])}>",
        "Stack" when type.TypeArguments.Count == 1 => $"VelaStack<{CSharpType(type.TypeArguments[0])}>",
        "RingBuffer" when type.TypeArguments.Count == 1 => $"RingBuffer<{CSharpType(type.TypeArguments[0])}>",
        "BitSet" => "BitSet",
        "SortedMap" when type.TypeArguments.Count == 2 => $"VelaSortedMap<{CSharpType(type.TypeArguments[0])}, {CSharpType(type.TypeArguments[1])}>",
        "SortedSet" when type.TypeArguments.Count == 1 => $"VelaSortedSet<{CSharpType(type.TypeArguments[0])}>",
        "Deque" when type.TypeArguments.Count == 1 => $"VelaDeque<{CSharpType(type.TypeArguments[0])}>",
        "PriorityQueue" when type.TypeArguments.Count == 1 => $"VelaPriorityQueue<{CSharpType(type.TypeArguments[0])}>",
        "LinkedList" when type.TypeArguments.Count == 1 => $"VelaLinkedList<{CSharpType(type.TypeArguments[0])}>",
        "Channel" when type.TypeArguments.Count == 1 => $"VelaChannel<{CSharpType(type.TypeArguments[0])}>",
        "OrderedMap" when type.TypeArguments.Count == 2 => $"VelaOrderedMap<{CSharpType(type.TypeArguments[0])}, {CSharpType(type.TypeArguments[1])}>",
        "MultiMap" when type.TypeArguments.Count == 2 => $"VelaMultiMap<{CSharpType(type.TypeArguments[0])}, {CSharpType(type.TypeArguments[1])}>",
        "LruCache" when type.TypeArguments.Count == 2 => $"VelaLruCache<{CSharpType(type.TypeArguments[0])}, {CSharpType(type.TypeArguments[1])}>",
        "Trie" when type.TypeArguments.Count == 1 => $"VelaTrie<{CSharpType(type.TypeArguments[0])}>",
        "UnionFind" when type.TypeArguments.Count == 1 => $"VelaUnionFind<{CSharpType(type.TypeArguments[0])}>",
        "Nil" => "object?",
        "<unknown>" => "object",
        _ when type.TypeArguments.Count == 0 => EscapeIdentifier(type.Name),
        _ => $"{EscapeIdentifier(type.Name)}<{string.Join(", ", type.TypeArguments.Select(CSharpType))}>"
    };

    private static string CSharpTaskType(VelaType type) => type.IsSameAs(VelaType.Unit)
        ? "Task"
        : $"Task<{CSharpType(type)}>";

    private static string DefaultValue(VelaType type) => type.Name switch
    {
        "Int" => "0",
        "UInt" => "0U",
        "Long" => "0L",
        "Float" => "0f",
        "Double" => "0d",
        "Decimal" => "0m",
        "Bool" => "false",
        "Text" => "string.Empty",
        _ => "default!"
    };

    private static string FormatGenericParameterNames(string[] names) => names.Length == 0
        ? string.Empty
        : $"<{string.Join(", ", names.Select(EscapeIdentifier))}>";

    private static string QuoteString(string value) => $"\"{EscapeText(value)}\"";

    /// <summary>Writes a text as it appears between the quotes of a C# literal.</summary>
    internal static string EscapeText(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            _ = character switch
            {
                '\\' => builder.Append("\\\\"),
                '"' => builder.Append("\\\""),
                '\n' => builder.Append("\\n"),
                '\r' => builder.Append("\\r"),
                '\t' => builder.Append("\\t"),
                _ when char.IsControl(character) => builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture)),
                _ => builder.Append(character)
            };
        }

        return builder.ToString();
    }

    private static string EscapeIdentifier(string identifier) => CSharpKeywords.Contains(identifier) ? $"@{identifier}" : identifier;

    private void Report(string code, TextSpan span, string message, string? help = null) => _diagnostics.ReportError(code, span, message, help);

    /// <param name="IntConstant">The compile-time value when the expression is a foldable Int constant.</param>
    /// <param name="IsConstant">Whether the code is a compile-time constant (literal-only, no side effects).</param>
    private sealed record ExpressionResult(VelaType Type, string Code, int? IntConstant = null, bool IsConstant = false)
    {
        private readonly string? _checkedCode;
        private string? _code = Code;

        /// <summary>Gets the C# expression, which reports its own failures.</summary>
        public string Code
        {
            get => _code ??= Build!();
            init => _code = value;
        }

        /// <summary>Creates <see cref="Code"/> when somebody needs it. An operand of a larger expression often does not.</summary>
        public Func<string>? Build { get; init; }

        /// <summary>Gets code with the same result whose checks are out of line, for the repetition that reports a failure.</summary>
        public string CheckedCode
        {
            get => _checkedCode ?? Code;
            init => _checkedCode = value;
        }

        public bool IsChecked => _checkedCode is not null;

        /// <summary>Gets the possible values of an Int or a Long, or null when nothing is known.</summary>
        public ValueRange? Range { get; init; }

        /// <summary>Gets the code that computes the value and tests nothing, if the expression has one.</summary>
        public PureValue? Pure { get; init; }

        /// <summary>Gets the value of an Int as an index of 64 bits.</summary>
        public WideIndex? Wide { get; init; }

        /// <summary>Gets whether an earlier part of the same statement has read the element with this index.</summary>
        public bool IsReadBefore { get; init; }

        /// <summary>Gets the parts of an assignment that can wait for a test.</summary>
        public PendingStore? Store { get; init; }
    }

    private sealed record BoundCallArguments(
        ExpressionResult[] Values,
        SyntaxNode[] Sources,
        int[] EmissionOrder,
        bool UseNamedEmission,
        CallEvaluationStep[] EvaluationSteps);

    private sealed record CallEvaluationStep(string Name, string Code);

    private sealed record CoreParameter(string Name, VelaType Type, string? DefaultCode = null);

    private sealed record VariableSymbol(VelaType Type, bool Mutable, string? Code = null, int? IntConstant = null, bool IsConstant = false)
    {
        public string Name { get; set; } = string.Empty;

        /// <summary>The C# expression that reads the binding.</summary>
        public string CSharpCode { get; set; } = Code ?? string.Empty;

        public BindingKind Kind { get; set; }

        public TextSpan Declaration { get; set; }

        public bool IsRead { get; set; }

        public bool IsAssigned { get; set; }

        public VelaSymbol? Semantic { get; set; }

        /// <summary>The values of an immutable Int or Long.</summary>
        public ValueRange? Range { get; set; }

        /// <summary>What reading a synthetic binding gives, when it is more than its code.</summary>
        public ExpressionResult? Value { get; init; }
    }

    private enum ConstraintKind
    {
        None,
        Comparable,
        Equatable,
        Numeric,
        Interface
    }

    /// <summary>The capability required of a generic type argument.</summary>
    private sealed record GenericConstraint(ConstraintKind Kind, ObjectSymbol? Interface = null, VelaType? InterfaceType = null)
    {
        public static GenericConstraint Unconstrained { get; } = new(ConstraintKind.None);
    }

    /// <summary>How a binding was introduced; unused-binding lints apply to locals and constants only.</summary>
    private enum BindingKind
    {
        Local,
        Parameter,
        Constant,
        LoopVariable,
        CatchVariable,
        PatternVariable,
        Synthetic
    }

    private sealed class ConstantSymbol(ConstStatementSyntax syntax)
    {
        public ConstStatementSyntax Syntax { get; } = syntax;

        public ExpressionResult? Value { get; set; }

        public bool IsEvaluating { get; set; }
    }

    private sealed record FunctionSymbol(FunctionDeclarationSyntax Syntax)
    {
        public string[] GenericNames { get; } = Syntax.GenericParameters.Select(static parameter => parameter.Identifier.Text).ToArray();
    }

    /// <summary>A declared type: its identity in the compilation, which is also its C# name, and the name users see.</summary>
    private abstract record TypeSymbol(string Key, string DisplayName)
    {
        public VelaType ToType(params VelaType[] arguments) => new(Key, arguments, DisplayName);
    }

    private sealed record RecordSymbol(RecordDeclarationSyntax Syntax, string Key, string DisplayName) : TypeSymbol(Key, DisplayName)
    {
        public string[] GenericNames { get; } = Syntax.GenericParameters.Select(static parameter => parameter.Identifier.Text).ToArray();
    }

    private sealed record ObjectSymbol(ObjectDeclarationSyntax Syntax, string Key, string DisplayName) : TypeSymbol(Key, DisplayName)
    {
        public string[] GenericNames { get; } = Syntax.GenericParameters.Select(static parameter => parameter.Identifier.Text).ToArray();
    }

    private sealed record EnumSymbol(EnumDeclarationSyntax Syntax, string Key, string DisplayName) : TypeSymbol(Key, DisplayName)
    {
        /// <summary>Gets whether any variant carries data, making the enum an algebraic data type.</summary>
        public bool IsAlgebraic { get; } = Syntax.Members.Any(static member => member.HasFields);

        public AlgebraicLayout? Layout { get; set; }
    }

    /// <summary>
    /// Storage plan of an algebraic enum: one tag plus fields shared by C# type across variants, since only one
    /// variant is active at a time.
    /// </summary>
    private sealed class AlgebraicLayout
    {
        public List<(string CSharpType, string Name)> Slots { get; } = [];

        public Dictionary<string, AlgebraicVariant> Variants { get; } = new(StringComparer.Ordinal);
    }

    private sealed record AlgebraicVariant(EnumMemberSyntax Member, VelaType[] FieldTypes, string[] SlotNames)
    {
        public IReadOnlyList<ParameterSyntax> Fields => Member.Fields ?? [];
    }

    private enum AttributeTarget
    {
        Function,
        Type,
        Method,
        Field,
        EnumMember,
        Variant,
        Local
    }

    private sealed class Scope(Scope? parent)
    {
        /// <summary>A C# variable and the scope that declares it. Scopes that reuse the name are chained.</summary>
        private sealed record CSharpName(Scope Scope, CSharpName? Next);

        private readonly Scope? _parent = parent;
        private readonly Dictionary<string, CSharpName> _csharpNames = parent?._csharpNames ?? new(StringComparer.Ordinal);
        private readonly Dictionary<string, VariableSymbol> _variables = new(StringComparer.Ordinal);
        private List<VariableSymbol>? _declared;
        private Dictionary<VariableSymbol, ValueRange>? _facts;

        /// <summary>Gets whether something is known here about the current value of a variable.</summary>
        public bool HasFacts => _facts is { Count: > 0 } || (_parent is not null && _parent.HasFacts);

        /// <summary>Gets the values that a variable can have at this point. The innermost scope knows most.</summary>
        public bool TryGetFact(VariableSymbol variable, out ValueRange range)
        {
            for (var current = this; current is not null; current = current._parent)
            {
                if (current._facts is not null && current._facts.TryGetValue(variable, out range))
                {
                    return true;
                }
            }

            range = default;
            return false;
        }

        public void SetFact(VariableSymbol variable, ValueRange range) =>
            (_facts ??= new(ReferenceEqualityComparer.Instance))[variable] = range;

        /// <summary>Discards what this scope and the ones around it know about a variable, because it changes.</summary>
        public void Forget(VariableSymbol variable)
        {
            for (var current = this; current is not null; current = current._parent)
            {
                current._facts?.Remove(variable);
            }
        }

        /// <summary>Gets the bindings declared directly in this scope, in declaration order.</summary>
        public IReadOnlyList<VariableSymbol> Declared => (IReadOnlyList<VariableSymbol>?)_declared ?? [];

        public bool TryAdd(string name, VariableSymbol symbol)
        {
            if (!_variables.TryAdd(name, symbol))
            {
                return false;
            }

            (_declared ??= []).Add(symbol);
            return true;
        }

        public bool TryLookup(string name, out VariableSymbol symbol)
        {
            if (_variables.TryGetValue(name, out symbol!))
            {
                return true;
            }

            return _parent is not null && _parent.TryLookup(name, out symbol!);
        }

        /// <summary>
        /// Chooses the C# name of a new variable. Vela lets a scope reuse a name of the scopes around it, or one that a
        /// block before it has declared. C# rejects both, so the second variable gets a suffix. Separate blocks can
        /// share a name in both languages. A variable with the name of a function gets one too, because C# hides the
        /// function in the whole block, and Vela only after the declaration.
        /// </summary>
        public string ReserveCSharpName(string name, bool isFunction)
        {
            var candidate = name;
            for (var suffix = 2; IsTaken(candidate) || (isFunction && suffix == 2); suffix++)
            {
                candidate = $"{name}__{suffix.ToString(CultureInfo.InvariantCulture)}";
            }

            _csharpNames[candidate] = new CSharpName(this, _csharpNames.GetValueOrDefault(candidate));
            return candidate;
        }

        private bool IsTaken(string name)
        {
            for (var used = _csharpNames.GetValueOrDefault(name); used is not null; used = used.Next)
            {
                if (IsInside(used.Scope) || used.Scope.IsInside(this))
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsInside(Scope other)
        {
            var current = this;
            while (current is not null && current != other)
            {
                current = current._parent;
            }

            return current is not null;
        }

        /// <summary>Gets every binding visible from this scope, innermost first, with shadowed names removed.</summary>
        public List<VariableSymbol> VisibleVariables()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var variables = new List<VariableSymbol>();
            for (var current = this; current is not null; current = current._parent)
            {
                foreach (var variable in current.Declared)
                {
                    if (seen.Add(variable.Name))
                    {
                        variables.Add(variable);
                    }
                }
            }

            return variables;
        }
    }
}
