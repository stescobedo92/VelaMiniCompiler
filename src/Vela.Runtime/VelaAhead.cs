using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.X86;

namespace Vela.Runtime;

/// <summary>
/// Asks the memory for the lists that a loop is going to use soon. The processor cannot guess which ones they are, and a
/// list that is not in its cache costs as much time as hundreds of instructions.
/// </summary>
/// <remarks>
/// This reads places that exist and changes nothing, so a wrong guess only wastes the request. .NET has no such instruction
/// for ARM64, where the loop runs as it is written.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class VelaAhead
{
    // How many positions before its use the program asks for a list, and then for its elements. Where the elements are is
    // only known when the list arrives. Measured with graphs of 100 to 1,000,000 nodes.
    private const int ListDistance = 12;
    private const int ElementDistance = 6;

    /// <summary>Asks for the lists that a loop uses after <paramref name="position"/>.</summary>
    /// <param name="lists">The lists.</param>
    /// <param name="order">The indexes of the lists, in the order in which the loop uses them.</param>
    /// <param name="position">The position in <paramref name="order"/> of the current iteration.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Lists<T>(VelaVector<VelaVector<T>> lists, VelaVector<int> order, int position) => Request(lists.Storage, order.Storage, position);

    /// <inheritdoc cref="Lists{T}(VelaVector{VelaVector{T}}, VelaVector{int}, int)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Lists<T>(VelaVector<VelaVector<T>> lists, VelaArray<int> order, int position) => Request(lists.Storage, order.Storage, position);

    /// <inheritdoc cref="Lists{T}(VelaVector{VelaVector{T}}, VelaVector{int}, int)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Lists<T>(VelaArray<VelaVector<T>> lists, VelaVector<int> order, int position) => Request(lists.Storage, order.Storage, position);

    /// <inheritdoc cref="Lists{T}(VelaVector{VelaVector{T}}, VelaVector{int}, int)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Lists<T>(VelaArray<VelaVector<T>> lists, VelaArray<int> order, int position) => Request(lists.Storage, order.Storage, position);

    /// <inheritdoc cref="Lists{T}(VelaVector{VelaVector{T}}, VelaVector{int}, int)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Lists<T>(VelaListTable<T> lists, VelaVector<int> order, int position) => Request(lists.Storage, order.Storage, position);

    /// <inheritdoc cref="Lists{T}(VelaVector{VelaVector{T}}, VelaVector{int}, int)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Lists<T>(VelaListTable<T> lists, VelaArray<int> order, int position) => Request(lists.Storage, order.Storage, position);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void Request<T>(VelaListRow<T>[] lists, int[] order, int position)
    {
        var last = position + ListDistance;
        if (!Sse.IsSupported || position < 0 || (uint)last >= (uint)order.Length)
        {
            return;
        }

        var far = order[last];
        if ((uint)far < (uint)lists.Length)
        {
            // A request for a place that has moved asks for something useless, and reads nothing.
            Sse.Prefetch0(Unsafe.AsPointer(ref lists[far]));
        }

        var near = order[position + ElementDistance];
        if ((uint)near < (uint)lists.Length && lists[near].Storage is { } next)
        {
            Fetch(next);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Request<T>(VelaVector<T>?[] lists, int[] order, int position)
    {
        // The storage of a list is longer than the list. The places after its end have no list, or an index that is not one of
        // the next ones, which does no harm.
        var last = position + ListDistance;
        if (!Sse.IsSupported || position < 0 || (uint)last >= (uint)order.Length)
        {
            return;
        }

        var far = order[last];
        if ((uint)far < (uint)lists.Length && lists[far] is { } list)
        {
            Fetch(list);
        }

        var near = order[position + ElementDistance];
        if ((uint)near < (uint)lists.Length && lists[near] is { } next)
        {
            Fetch(next.Storage);
        }
    }

    /// <summary>Asks for the fields of an object, or for the length and the first elements of an array.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void Fetch(object value) =>
        Sse.Prefetch0(Unsafe.AsPointer(ref Unsafe.As<Content>(value).First));

    /// <summary>Gives a name to the memory after the header of any object. Nothing creates one.</summary>
    private sealed class Content
    {
#pragma warning disable CS0649 // The field is only a place.
        internal byte First;
#pragma warning restore CS0649
    }
}
