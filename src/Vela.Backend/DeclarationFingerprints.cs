using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Vela.Backend.Semantics;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Computes a content key for every function and method body. The key covers the text of the body, its position and
/// imports, and the interface of each declaration that its names can reach: signatures, fields, enums and constants,
/// but not the bodies of other functions, except the short ones that a call can be replaced with. It also covers whether
/// the function gets an inlining hint, which depends on its calls. Equal keys therefore mean equal generated code.
/// </summary>
/// <remarks>
/// Names are matched by text without resolving them. A local that shadows a declaration only adds a dependency, which
/// costs an extra emission and cannot hide a change.
/// </remarks>
internal sealed class DeclarationFingerprints
{
    private readonly SourceText _source;
    private readonly Func<TextSpan, TextLocation> _getLocation;
    private readonly Dictionary<string, UInt128> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _names = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> _lookup;
    private readonly UInt128[] _interfaces;
    private readonly UInt128 _program;
    private readonly KeyBuilder _key = new();

    /// <param name="program">Every option outside the source text that changes generated code.</param>
    /// <param name="isExpandable">Tells whether the code of a function can be written in the functions that call it.</param>
    /// <param name="getStructs">Returns the parameters that receive functions as structs, which changes how others call it.</param>
    /// <param name="getBodyKind">Returns how .NET and the functions that call another one treat its body. A method comes with its type.</param>
    public DeclarationFingerprints(
        CompilationUnitSyntax root,
        SourceText source,
        Func<TextSpan, TextLocation> getLocation,
        Func<TextSpan, string?>? getPackage,
        VelaModuleIndex modules,
        IEnumerable<string> program,
        Func<FunctionDeclarationSyntax, bool> isExpandable,
        Func<FunctionDeclarationSyntax, int[]> getStructs,
        Func<FunctionDeclarationSyntax, StatementSyntax, int> getBodyKind)
    {
        _source = source;
        _getLocation = getLocation;
        _lookup = _names.GetAlternateLookup<ReadOnlySpan<char>>();
        _program = HashProgram(root, modules, program);
        HashFiles(root, getPackage);

        var declarations = new List<(StatementSyntax Syntax, int Name)>(root.Members.Count);
        foreach (var member in root.Members)
        {
            var name = member switch
            {
                FunctionDeclarationSyntax function => function.Identifier.Text,
                RecordDeclarationSyntax record => record.Identifier.Text,
                ObjectDeclarationSyntax declaration => declaration.Identifier.Text,
                EnumDeclarationSyntax enumeration => enumeration.Identifier.Text,
                ConstStatementSyntax constant => constant.Identifier.Text,
                _ => null
            };
            if (name is null)
            {
                continue;
            }

            if (!_names.TryGetValue(name, out var index))
            {
                index = _names.Count;
                _names.Add(name, index);
            }

            declarations.Add((member, index));
        }

        var own = new UInt128[_names.Count];
        var uses = new List<int>?[_names.Count];
        foreach (var (syntax, name) in declarations)
        {
            // Modules may repeat a name, so a name stands for all of its declarations.
            _key.Append(own[name]);
            _key.Append(FileOf(syntax.Span));
            var isWritten = syntax is FunctionDeclarationSyntax function && isExpandable(function);
            if (isWritten)
            {
                // Its failures report where they happen, so the code also changes when the function moves.
                AppendLocation(StartOf(syntax));
            }

            foreach (var parameter in ParametersOf(syntax))
            {
                // Each call that leaves out the parameter has the code of its default value, which can fail too.
                if (parameter.DefaultValue is { } value and not LiteralExpressionSyntax)
                {
                    AppendLocation(value.Span.Start);
                }
            }

            foreach (var index in syntax is FunctionDeclarationSyntax receiver ? getStructs(receiver) : [])
            {
                _key.Append(index);
            }

            foreach (var body in FunctionsOf(syntax))
            {
                _key.Append(getBodyKind(body, syntax));
            }

            foreach (var span in isWritten ? [TextSpan.FromBounds(StartOf(syntax), syntax.Span.End)] : InterfaceOf(syntax))
            {
                var text = _source.Text.AsSpan(span.Start, span.Length);
                _key.Append(text);
                CollectNames(text, uses[name] ??= []);
            }

            own[name] = _key.Finish();
        }

        _interfaces = CombineReachable(own, uses, _key);
    }

    /// <summary>Returns the key of a body. <paramref name="owner"/> is the declaring type of a method.</summary>
    public UInt128 Of(FunctionDeclarationSyntax function, string? owner)
    {
        var start = StartOf(function);
        var location = _getLocation(new TextSpan(start, 0));
        var text = _source.Text.AsSpan(start, function.Body.Span.End - start);
        _key.Append(_program);
        _key.Append(_files[location.FilePath]);
        _key.Append(location.Line);
        _key.Append(location.Column);
        _key.Append(owner is null ? UInt128.Zero : _interfaces[_names[owner]]);
        _key.Append(text);
        foreach (var name in new NameEnumerator(text))
        {
            if (_lookup.TryGetValue(name, out var index))
            {
                _key.Append(_interfaces[index]);
            }
        }

        return _key.Finish();
    }

    /// <summary>Aliases of library modules and packages are shared by all files, so their imports are part of every key.</summary>
    private UInt128 HashProgram(CompilationUnitSyntax root, VelaModuleIndex modules, IEnumerable<string> program)
    {
        foreach (var option in program)
        {
            _key.Append(option);
        }

        foreach (var member in root.Members)
        {
            if (member is IncludeDirectiveSyntax include && !modules.Handles(include))
            {
                _key.Append(include.PackageName);
                _key.Append(include.Alias?.Text);
            }
        }

        return _key.Finish();
    }

    private void HashFiles(CompilationUnitSyntax root, Func<TextSpan, string?>? getPackage)
    {
        var imports = new Dictionary<string, List<IncludeDirectiveSyntax>>(StringComparer.Ordinal);
        var packages = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var member in root.Members)
        {
            var file = _getLocation(member.Span).FilePath;
            packages.TryAdd(file, getPackage?.Invoke(member.Span));
            if (member is IncludeDirectiveSyntax include)
            {
                if (!imports.TryGetValue(file, out var directives))
                {
                    imports[file] = directives = [];
                }

                directives.Add(include);
            }
        }

        foreach (var (file, package) in packages)
        {
            _key.Append(file);
            _key.Append(package);
            foreach (var include in imports.GetValueOrDefault(file) ?? [])
            {
                _key.Append(include.IsModule ? 1 : 0);
                _key.Append(include.PackageName);
                _key.Append(include.Alias?.Text);
            }

            _files[file] = _key.Finish();
        }
    }

    private UInt128 FileOf(TextSpan span) => _files[_getLocation(span).FilePath];

    private void AppendLocation(int position)
    {
        var location = _getLocation(new TextSpan(position, 0));
        _key.Append(location.Line);
        _key.Append(location.Column);
    }

    /// <summary>Returns the parameters that a call to a declaration, or to one of its methods, can leave out or supply.</summary>
    private static IEnumerable<ParameterSyntax> ParametersOf(StatementSyntax declaration) => declaration switch
    {
        FunctionDeclarationSyntax function => function.Parameters,
        RecordDeclarationSyntax record => record.Members.OfType<RecordMethodSyntax>().SelectMany(static method => method.Function.Parameters),
        ObjectDeclarationSyntax type => type.ConstructorParameters.Concat(type.Members.SelectMany(static member => member switch
        {
            ObjectMethodSyntax method => method.Function.Parameters,
            InterfaceMethodSyntax method => method.Parameters,
            _ => []
        })),
        _ => []
    };

    /// <summary>Returns the parts of a declaration that other declarations can observe.</summary>
    private static IEnumerable<TextSpan> InterfaceOf(StatementSyntax declaration)
    {
        var position = StartOf(declaration);
        foreach (var body in FunctionsOf(declaration).Select(static function => function.Body))
        {
            yield return TextSpan.FromBounds(position, body.Span.Start);
            position = body.Span.End;
        }

        if (declaration.Span.End > position)
        {
            yield return TextSpan.FromBounds(position, declaration.Span.End);
        }
    }

    /// <summary>Returns the functions that a declaration has, in the order in which a key asks about them.</summary>
    internal static IEnumerable<FunctionDeclarationSyntax> FunctionsOf(StatementSyntax declaration) => declaration switch
    {
        FunctionDeclarationSyntax function => [function],
        RecordDeclarationSyntax record => record.Members.OfType<RecordMethodSyntax>().Select(static method => method.Function),
        ObjectDeclarationSyntax type => type.Members.OfType<ObjectMethodSyntax>().Select(static method => method.Function),
        _ => []
    };

    private static int StartOf(StatementSyntax declaration)
    {
        var attributes = declaration switch
        {
            FunctionDeclarationSyntax function => function.Attributes,
            RecordDeclarationSyntax record => record.Attributes,
            ObjectDeclarationSyntax type => type.Attributes,
            EnumDeclarationSyntax enumeration => enumeration.Attributes,
            _ => null
        };
        var start = Math.Min(declaration.Span.Start, declaration.Visibility?.Span.Start ?? int.MaxValue);
        return attributes is [var first, ..] ? Math.Min(start, first.Span.Start) : start;
    }

    private void CollectNames(ReadOnlySpan<char> text, List<int> uses)
    {
        foreach (var name in new NameEnumerator(text))
        {
            if (_lookup.TryGetValue(name, out var index) && (uses.Count == 0 || uses[^1] != index))
            {
                uses.Add(index);
            }
        }
    }

    /// <summary>
    /// Extends each hash with everything reachable from it. Declarations that refer to each other share one hash, so
    /// this visits strongly connected components in dependency order, with an explicit stack for long chains.
    /// </summary>
    private static UInt128[] CombineReachable(UInt128[] own, List<int>?[] uses, KeyBuilder key)
    {
        var result = new UInt128[own.Length];
        var order = new int[own.Length];
        var low = new int[own.Length];
        var done = new bool[own.Length];
        var component = new Stack<int>();
        var pending = new Stack<(int Node, int Next)>();
        var members = new List<UInt128>();
        var children = new List<UInt128>();
        var visited = 0;
        for (var start = 0; start < own.Length; start++)
        {
            if (order[start] != 0)
            {
                continue;
            }

            pending.Push((start, 0));
            while (pending.TryPop(out var frame))
            {
                var (node, next) = frame;
                if (next == 0)
                {
                    order[node] = low[node] = ++visited;
                    component.Push(node);
                }

                var edges = uses[node];
                var descended = false;
                for (; edges is not null && next < edges.Count; next++)
                {
                    var target = edges[next];
                    if (order[target] == 0)
                    {
                        // Revisit this edge afterwards to take the lowest order that the target reached.
                        pending.Push((node, next + 1));
                        pending.Push((target, 0));
                        descended = true;
                        break;
                    }

                    if (!done[target])
                    {
                        low[node] = Math.Min(low[node], low[target]);
                    }
                }

                if (descended)
                {
                    continue;
                }

                if (low[node] == order[node])
                {
                    members.Clear();
                    children.Clear();
                    var first = component.Count;
                    foreach (var item in component)
                    {
                        first--;
                        members.Add(own[item]);
                        foreach (var target in uses[item] ?? [])
                        {
                            if (done[target])
                            {
                                children.Add(result[target]);
                            }
                        }

                        if (item == node)
                        {
                            break;
                        }
                    }

                    members.Sort();
                    children.Sort();
                    foreach (var hash in members)
                    {
                        key.Append(hash);
                    }

                    key.Append(members.Count);
                    foreach (var hash in children)
                    {
                        key.Append(hash);
                    }

                    var combined = key.Finish();
                    while (component.Count > first)
                    {
                        var item = component.Pop();
                        done[item] = true;
                        result[item] = combined;
                    }
                }

                if (pending.TryPeek(out var parent) && !done[node])
                {
                    low[parent.Node] = Math.Min(low[parent.Node], low[node]);
                }
            }
        }

        return result;
    }

    /// <summary>Enumerates identifier-shaped words, including those inside comments and string interpolations.</summary>
    private ref struct NameEnumerator(ReadOnlySpan<char> text)
    {
        private ReadOnlySpan<char> _rest = text;

        public ReadOnlySpan<char> Current { get; private set; }

        public readonly NameEnumerator GetEnumerator() => this;

        public bool MoveNext()
        {
            var start = 0;
            while (start < _rest.Length && !IsPart(_rest[start]))
            {
                start++;
            }

            var end = start;
            while (end < _rest.Length && IsPart(_rest[end]))
            {
                end++;
            }

            Current = _rest[start..end];
            _rest = _rest[end..];
            return end > start;
        }

        private static bool IsPart(char value) => char.IsLetterOrDigit(value) || value == '_';
    }

    /// <summary>Collects length-prefixed values in one reused buffer and hashes them together.</summary>
    private sealed class KeyBuilder
    {
        private byte[] _buffer = new byte[4096];
        private int _length;

        public void Append(ReadOnlySpan<char> text)
        {
            Append(text.Length);
            var bytes = MemoryMarshal.AsBytes(text);
            bytes.CopyTo(Reserve(bytes.Length));
        }

        public void Append(string? text)
        {
            if (text is null)
            {
                Append(-1);
                return;
            }

            Append(text.AsSpan());
        }

        public void Append(int value) => BinaryPrimitives.WriteInt32LittleEndian(Reserve(sizeof(int)), value);

        public void Append(UInt128 value) => BinaryPrimitives.WriteUInt128LittleEndian(Reserve(16), value);

        public UInt128 Finish()
        {
            Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
            _ = SHA256.HashData(_buffer.AsSpan(0, _length), digest);
            _length = 0;
            return BinaryPrimitives.ReadUInt128LittleEndian(digest);
        }

        private Span<byte> Reserve(int count)
        {
            if (_buffer.Length - _length < count)
            {
                Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + count));
            }

            var span = _buffer.AsSpan(_length, count);
            _length += count;
            return span;
        }
    }
}
