using System.Collections.Frozen;

namespace Vela.Backend.Semantics;

/// <summary>A function the compiler provides without a declaration, such as <c>print</c> or <c>List</c>.</summary>
/// <param name="Name">The name used at call sites.</param>
/// <param name="Signature">The signature shown by editors.</param>
/// <param name="Summary">One sentence describing what it does.</param>
public sealed record VelaBuiltin(string Name, string Signature, string Summary);

/// <summary>
/// The built-in functions the emitter recognizes by name. Editors use it for hover and completion; the emitter keeps
/// its own dispatch, so this table only describes them.
/// </summary>
public static class VelaBuiltins
{
    private static readonly VelaBuiltin[] Entries =
    [
        new("print", "fn print(value: Any) -> Void", "Writes the value and a line break to standard output."),
        new("some", "fn some<T>(value: T) -> Option<T>", "Wraps a value in a present Option; write the type argument, as in some<Int>(1)."),
        new("none", "fn none<T>() -> Option<T>", "Creates an empty Option; write the type argument, as in none<Int>()."),
        new("ok", "fn ok<T, E>(value: T) -> Result<T, E>", "Creates a successful Result; write both type arguments, as in ok<Int, Text>(1)."),
        new("err", "fn err<T, E>(error: E) -> Result<T, E>", "Creates a failed Result; write both type arguments, as in err<Int, Text>(\"bad\")."),
        new("unbox", "fn unbox<T>(value: Any) -> T", "Reads a boxed Any value as T; fails when it holds another type."),
        new("try_unbox", "fn try_unbox<T>(value: Any) -> Option<T>", "Reads a boxed Any value as T, or returns None when it holds another type."),
        new("Int", "fn Int(value: Numeric) -> Int", "Converts a number to Int, failing on overflow."),
        new("UInt", "fn UInt(value: Numeric) -> UInt", "Converts a number to UInt, failing on overflow or a negative value."),
        new("Long", "fn Long(value: Numeric) -> Long", "Converts a number to Long, failing on overflow."),
        new("Float", "fn Float(value: Numeric) -> Float", "Converts a number to Float."),
        new("Double", "fn Double(value: Numeric) -> Double", "Converts a number to Double."),
        new("Decimal", "fn Decimal(value: Numeric) -> Decimal", "Converts a number to Decimal, failing on overflow."),
        new("List", "fn List<T>(capacity: Int = 0) -> List<T>", "Creates an empty growable list, optionally with room for capacity elements."),
        new("Vector", "fn Vector<T>(capacity: Int = 0) -> Vector<T>", "Creates an empty growable vector, optionally with room for capacity elements."),
        new("Array", "fn Array<T>(length: Int) -> Array<T>", "Creates a fixed-length array of default values."),
        new("HashMap", "fn HashMap<K, V>() -> HashMap<K, V>", "Creates an empty hash map."),
        new("HashSet", "fn HashSet<T>() -> HashSet<T>", "Creates an empty hash set."),
        new("SortedMap", "fn SortedMap<K, V>() -> SortedMap<K, V>", "Creates an empty map ordered by key."),
        new("SortedSet", "fn SortedSet<T>() -> SortedSet<T>", "Creates an empty ordered set."),
        new("Queue", "fn Queue<T>() -> Queue<T>", "Creates an empty first-in, first-out queue."),
        new("Stack", "fn Stack<T>() -> Stack<T>", "Creates an empty last-in, first-out stack."),
        new("Deque", "fn Deque<T>() -> Deque<T>", "Creates an empty double-ended queue."),
        new("PriorityQueue", "fn PriorityQueue<T>() -> PriorityQueue<T>", "Creates an empty priority queue that serves the smallest value first."),
        new("LinkedList", "fn LinkedList<T>() -> LinkedList<T>", "Creates an empty doubly linked list."),
        new("RingBuffer", "fn RingBuffer<T>(capacity: Int) -> RingBuffer<T>", "Creates a fixed-capacity buffer that overwrites its oldest element."),
        new("BitSet", "fn BitSet(length: Int) -> BitSet", "Creates a fixed-length set of bits, all cleared."),
        new("Channel", "fn Channel<T>(capacity: Int = 0) -> Channel<T>", "Creates a typed communication channel; capacity 0 means unbounded, a positive capacity bounds the buffer."),
        new("OrderedMap", "fn OrderedMap<K, V>(capacity: Int = 0) -> OrderedMap<K, V>", "Creates a map that iterates keys in first-insertion order."),
        new("MultiMap", "fn MultiMap<K, V>(capacity: Int = 0) -> MultiMap<K, V>", "Creates a map from each key to an ordered list of values."),
        new("LruCache", "fn LruCache<K, V>(capacity: Int) -> LruCache<K, V>", "Creates a bounded cache that evicts the least recently used entry."),
        new("Trie", "fn Trie<V>() -> Trie<V>", "Creates a prefix tree keyed by Text."),
        new("UnionFind", "fn UnionFind<T>() -> UnionFind<T>", "Creates a disjoint-set union structure."),
        new("FrozenMap", "fn FrozenMap<K, V>(source: HashMap<K, V>) -> FrozenMap<K, V>", "Takes a read-only snapshot of the map."),
        new("FrozenSet", "fn FrozenSet<T>(source: HashSet<T>) -> FrozenSet<T>", "Takes a read-only membership snapshot."),
        new("Slice", "fn Slice<T>(array: Array<T>, start: Int, length: Int) -> Slice<T>", "Creates a window that shares the original array."),
        new("SmallList", "fn SmallList<T>() -> SmallList<T>", "Stores the first four items inline."),
        new("Matrix", "fn Matrix<T>(rows: Int, columns: Int) -> Matrix<T>", "Allocates a dense row-major matrix."),
        new("Tensor", "fn Tensor<T>(shape: List<Int>) -> Tensor<T>", "Allocates a dense tensor with the supplied dimensions."),
        new("CsrGraph", "fn CsrGraph(rows: List<List<Int>>) -> CsrGraph", "Packs a directed graph into compressed rows."),
        new("ColumnarTable", "fn ColumnarTable<T>(rows: Int) -> ColumnarTable<T>", "Creates a fixed-height table of named arrays."),
    ];

    private static readonly FrozenDictionary<string, VelaBuiltin> ByName = Entries.ToFrozenDictionary(static entry => entry.Name, StringComparer.Ordinal);
    private static readonly FrozenDictionary<string, VelaBuiltin>.AlternateLookup<ReadOnlySpan<char>> ByNameSpan = ByName.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>Gets every built-in function, in a stable order.</summary>
    public static IReadOnlyList<VelaBuiltin> All => Entries;

    /// <summary>Finds a built-in function by name without allocating.</summary>
    public static bool TryGet(ReadOnlySpan<char> name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out VelaBuiltin? builtin) =>
        ByNameSpan.TryGetValue(name, out builtin);
}
