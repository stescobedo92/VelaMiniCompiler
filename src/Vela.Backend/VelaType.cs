using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace Vela.Backend;

/// <summary>Represents a Vela type after names have been resolved.</summary>
public sealed class VelaType
{
#pragma warning disable CA1720 // The field names intentionally match the Vela language surface.
    public static readonly VelaType Unknown = new("<unknown>");
    public static readonly VelaType Int = new("Int");
    public static readonly VelaType UInt = new("UInt");
    public static readonly VelaType Long = new("Long");
    public static readonly VelaType Float = new("Float");
    public static readonly VelaType Double = new("Double");
    public static readonly VelaType Decimal = new("Decimal");
    public static readonly VelaType Bool = new("Bool");
    public static readonly VelaType Text = new("Text");
    public static readonly VelaType Date = new("Date");
    public static readonly VelaType Instant = new("Instant");
    public static readonly VelaType Uuid = new("Uuid");
    public static readonly VelaType Bytes = new("Bytes");
    public static readonly VelaType ByteStream = new("ByteStream");
    public static readonly VelaType Secret = new("Secret");
    public static readonly VelaType CryptoKey = new("CryptoKey");
    public static readonly VelaType PasswordCheck = new("PasswordCheck");
    public static readonly VelaType DuckDatabase = new("DuckDatabase");
    public static readonly VelaType Any = new("Any");
    public static readonly VelaType TcpConnection = new("TcpConnection");
    public static readonly VelaType GuiForm = new("GuiForm");
    public static readonly VelaType GuiControl = new("GuiControl");
    public static readonly VelaType HttpServer = new("HttpServer");
    public static readonly VelaType GraphqlSchema = new("GraphqlSchema");
    public static readonly VelaType GrpcServer = new("GrpcServer");
    public static readonly VelaType GrpcClient = new("GrpcClient");
    public static readonly VelaType GrpcCall = new("GrpcCall");
    public static readonly VelaType GrpcError = new("GrpcError");
    public static readonly VelaType View = new("View");
    public static readonly VelaType AppResponse = new("AppResponse");
    public static readonly VelaType SqliteDatabase = new("SqliteDatabase");
    public static readonly VelaType PostgresDatabase = new("PostgresDatabase");
    public static readonly VelaType Cancellation = new("Cancellation");
    public static readonly VelaType Mutex = new("Mutex");
    public static readonly VelaType RwLock = new("RwLock");
    public static readonly VelaType TaskGroup = new("TaskGroup");
    public static readonly VelaType HttpRequest = new("HttpRequest");
    public static readonly VelaType HttpResponse = new("HttpResponse");
    public static readonly VelaType HttpStream = new("HttpStream");
    public static readonly VelaType ProcessResult = new("ProcessResult");
    public static readonly VelaType ServiceCollection = new("ServiceCollection");
    public static readonly VelaType ServiceProvider = new("ServiceProvider");
    public static readonly VelaType ServiceScope = new("ServiceScope");
    public static readonly VelaType TextBuilder = new("TextBuilder");
    public static readonly VelaType Double4 = new("Double4");
    public static readonly VelaType Mask4 = new("Mask4");
    public static readonly VelaType Unit = new("Unit");
    public static readonly VelaType Nil = new("Nil");

    /// <summary>The type of <c>[]</c> until its place says which list it is.</summary>
    internal static readonly VelaType EmptyList = new("[]", displayName: "an empty list");
#pragma warning restore CA1720

    /// <summary>Compatibility alias for Vela's default signed whole number type.</summary>
    public static VelaType WholeNumber => Int;

    /// <summary>Compatibility alias for Vela's default floating-point literal type.</summary>
    public static VelaType FloatingPoint => Double;

    // Declared after the instances it holds: static fields are initialized in textual order.
    private static readonly FrozenDictionary<string, VelaType> BuiltIns = new Dictionary<string, VelaType>(StringComparer.Ordinal)
    {
        ["Int"] = Int,
        ["UInt"] = UInt,
        ["Long"] = Long,
        ["Float"] = Float,
        ["Double"] = Double,
        ["Decimal"] = Decimal,
        ["Bool"] = Bool,
        ["Text"] = Text,
        ["String"] = Text,
        ["Date"] = Date,
        ["Instant"] = Instant,
        ["Uuid"] = Uuid,
        ["Bytes"] = Bytes,
        ["ByteStream"] = ByteStream,
        ["Secret"] = Secret,
        ["CryptoKey"] = CryptoKey,
        ["PasswordCheck"] = PasswordCheck,
        ["DuckDatabase"] = DuckDatabase,
        ["Any"] = Any,
        ["TcpConnection"] = TcpConnection,
        ["GuiForm"] = GuiForm,
        ["GuiControl"] = GuiControl,
        ["HttpServer"] = HttpServer,
        ["GraphqlSchema"] = GraphqlSchema,
        ["GrpcServer"] = GrpcServer,
        ["GrpcClient"] = GrpcClient,
        ["GrpcCall"] = GrpcCall,
        ["GrpcError"] = GrpcError,
        ["AppResponse"] = AppResponse,
        ["SqliteDatabase"] = SqliteDatabase,
        ["PostgresDatabase"] = PostgresDatabase,
        ["Cancellation"] = Cancellation,
        ["Mutex"] = Mutex,
        ["RwLock"] = RwLock,
        ["TaskGroup"] = TaskGroup,
        ["HttpRequest"] = HttpRequest,
        ["HttpResponse"] = HttpResponse,
        ["HttpStream"] = HttpStream,
        ["ProcessResult"] = ProcessResult,
        ["ServiceCollection"] = ServiceCollection,
        ["ServiceProvider"] = ServiceProvider,
        ["ServiceScope"] = ServiceScope,
        ["TextBuilder"] = TextBuilder,
        ["Double4"] = Double4,
        ["Mask4"] = Mask4,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// The most characters of a name that messages show whole and that the compiler repeats without a limit. A type that
    /// repeats another one can have a name much longer than the program that uses it, because its arguments are shared objects.
    /// </summary>
    internal const int LongName = 512;

    public VelaType(string name, IReadOnlyList<VelaType>? typeArguments = null, string? displayName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        DisplayName = displayName ?? name;
        TypeArguments = typeArguments ?? [];
        var size = (long)name.Length;
        for (var index = 0; index < TypeArguments.Count; index++)
        {
            size += TypeArguments[index].Size + 2;
        }

        Size = (int)Math.Min(size, int.MaxValue);
    }

    /// <summary>Gets the identity of the type: unique in a compilation, even when several modules reuse a name.</summary>
    public string Name { get; }

    /// <summary>Gets the name shown to users: <c>module.Name</c> when several modules declare it, otherwise <see cref="Name"/>.</summary>
    public string DisplayName { get; }

    public IReadOnlyList<VelaType> TypeArguments { get; }

    /// <summary>Gets how many characters the name of the type has with its arguments, or <see cref="int.MaxValue"/> when there are more.</summary>
    internal int Size { get; }

    /// <summary>Returns the built-in type without type arguments that source code calls <paramref name="name"/>.</summary>
    internal static bool TryGetBuiltIn(string name, [NotNullWhen(true)] out VelaType? type) => BuiltIns.TryGetValue(name, out type);

    /// <summary>Returns whether <paramref name="name"/> is a built-in type that keeps its name and may take type arguments.</summary>
    internal static bool IsBuiltInGeneric(string name) => StorageArity(name) >= 0 || name is "Array" or "Result" or "Option" or "Future" or "HashMap" or "HashSet" or "Queue" or "Stack" or "RingBuffer" or "BitSet" or "SortedMap" or "SortedSet" or "Deque" or "PriorityQueue" or "LinkedList" or "Channel" or "OrderedMap" or "MultiMap" or "LruCache" or "Trie" or "UnionFind" or "GrpcStream" or "View" or "AppContext" or "AppTest";

    internal static int StorageArity(string name) => name switch
    {
        "CsrGraph" => 0,
        "FrozenSet" or "Matrix" or "Tensor" or "Slice" or "SmallList" or "ColumnarTable" => 1,
        "FrozenMap" => 2,
        _ => -1
    };

    /// <summary>Returns whether the compiler gives <paramref name="name"/> a meaning of its own as a type.</summary>
    internal static bool IsBuiltIn(string name) =>
        BuiltIns.ContainsKey(name) || IsBuiltInGeneric(name) || name is "List" or "Vector" or "Tuple" or "Fn" or "Nil" or "Void" or "Unit";

    public bool IsUnknown => Name == Unknown.Name;

    public bool IsNumeric => Name is "Int" or "UInt" or "Long" or "Float" or "Double" or "Decimal";

    public bool IsOptional => Name == "Option" && TypeArguments.Count == 1;

    public bool IsFuture => Name == "Future" && TypeArguments.Count == 1;

    public bool IsSameAs(VelaType other)
    {
        if (!string.Equals(Name, other.Name, StringComparison.Ordinal) || TypeArguments.Count != other.TypeArguments.Count)
        {
            return false;
        }

        for (var index = 0; index < TypeArguments.Count; index++)
        {
            if (!TypeArguments[index].IsSameAs(other.TypeArguments[index]))
            {
                return false;
            }
        }

        return true;
    }

    public VelaType Substitute(IReadOnlyDictionary<string, VelaType> substitutions)
    {
        if (substitutions.TryGetValue(Name, out var replacement) && TypeArguments.Count == 0)
        {
            return replacement;
        }

        if (TypeArguments.Count == 0)
        {
            return this;
        }

        return new VelaType(Name, TypeArguments.Select(type => type.Substitute(substitutions)).ToArray(), DisplayName);
    }

    public override string ToString() => TypeArguments.Count == 0
        ? DisplayName
        : Size > LongName ? DisplayName + "<...>"
        : $"{DisplayName}<{string.Join(", ", TypeArguments.Select(static type => type.ToString()))}>";
}
