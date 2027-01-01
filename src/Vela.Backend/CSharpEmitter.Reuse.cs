using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>Reuses the generated code of functions and methods whose inputs did not change.</summary>
internal sealed partial class CSharpEmitter
{
    /// <summary>The state before a body is emitted. A body is stored only if nothing outside its own text changed.</summary>
    private readonly record struct BodyMark(bool IsReusable, UInt128 Key, int Start, int Diagnostics, int SharedUses);

    private void PrepareReuse(CompilationUnitSyntax root)
    {
        // Tooling and instrumentation need to visit every node, and loan checks follow calls through every body.
        if (_semantic is not null || _options.Coverage || _options.DebugHooks
            || _options.Profile || _options.OptimizationReport is not null || _options.HotFunctions is not null || _libraryMode || _imports.Count != 0
            || _coreModuleAliases.ContainsValue("vela.core.stream") || _coreModuleAliases.ContainsValue("vela.core.ownership")
            || _coreModuleAliases.ContainsValue(ParallelModule))
        {
            return;
        }

        // A key asks what every body is, which looks at the types that it receives and reports their errors. Asking here, in
        // the order of the keys, gives the errors the same order when there is no stored code.
        foreach (var member in root.Members)
        {
            if (member is FunctionDeclarationSyntax function)
            {
                _ = IsExpandable(function);
                _ = SpecializedParameters(function);
            }

            foreach (var body in DeclarationFingerprints.FunctionsOf(member))
            {
                _ = KindIn(body, member);
            }
        }

        if (_options.SyntaxCache is not { } cache)
        {
            return;
        }

        // Reused bodies are never lowered, so an intermediate model would be incomplete.
        Intermediate.IsRecording = false;
        cache.BeginEmission();
        _fingerprints = new DeclarationFingerprints(root, _source, _getLocation, _getPackage, _modules,
            _options.NuGet.Select(static package => package.ToString()).Append(_optimize ? "optimized" : "checked").Append(UsesValueRecords ? "values" : "references"),
            IsExpandable,
            SpecializedParameters,
            (function, declaration) => (int)KindIn(function, declaration));
    }

    /// <summary>Returns what the functions that call a function, or a method of a declared type, do with its body.</summary>
    private BodyKind KindIn(FunctionDeclarationSyntax function, StatementSyntax declaration) => KindOf(function, declaration switch
    {
        RecordDeclarationSyntax record => FindDeclaredType(_modules.TypeKey(record.Identifier)),
        ObjectDeclarationSyntax type => FindDeclaredType(_modules.TypeKey(type.Identifier)),
        _ => null
    });

    /// <summary>
    /// Restarts the numbering of temporaries, which only have to be unique inside one C# method. The code of a
    /// declaration then does not depend on what was emitted before it.
    /// </summary>
    private void BeginDeclaration()
    {
        _lineFile = null;
        _switchIdentifier = 0;
        _deferScopeIdentifier = 0;
        _deferSnapshotIdentifier = 0;
        _destructuringIdentifier = 0;
        _callArgumentIdentifier = 0;
        _compoundIdentifier = 0;
        _rangeIdentifier = 0;
        _armIdentifier = 0;
        _valueIdentifier = 0;
        _hasClosures = true;
        _hasHandlers = true;
        _body = default;
        _namesUsed = null;
        _group = null;
        _functionStructs = null;
        _written = null;
        _caller = null;
        _staysCall = false;
        InspectStatements(null, null);
    }

    /// <summary>Starts the code of a function or method, or writes the stored one if nothing that it depends on changed.</summary>
    /// <param name="owner">The name of the type that has the method, or null for a function.</param>
    /// <param name="container">The type that has the method.</param>
    private bool TryReuse(FunctionDeclarationSyntax function, string? owner, TypeSymbol? container, out BodyMark mark)
    {
        BeginDeclaration();
        BeginBody(container is null ? _modules.FunctionKey(function.Identifier) : MethodBody(container.Key, function.Identifier.Text), function, container);
        if (_fingerprints is null || function.FfiKeyword is not null)
        {
            mark = default;
            return false;
        }

        var key = _fingerprints.Of(function, owner);
        mark = new BodyMark(true, key, _writer.Length, _diagnostics.Items.Count, _sharedUses);
        if (_options.SyntaxCache!.TryReuse(key, _writer) is not { } summary)
        {
            return false;
        }

        _written!.Summary = summary;
        FinishBody();
        return true;
    }

    /// <summary>Ends the code of a function, a method or the script, and stores it if nothing outside its own text changed.</summary>
    /// <param name="code">The syntax of the body.</param>
    private void EndBody(in BodyMark mark, params IEnumerable<SyntaxNode> code)
    {
        SummarizeBody(code);
        if (mark.IsReusable && _sizeError is null && mark.Diagnostics == _diagnostics.Items.Count && mark.SharedUses == _sharedUses)
        {
            _options.SyntaxCache!.Save(mark.Key, _written!.Summary, _writer.Since(mark.Start));
        }

        FinishBody();
    }
}
