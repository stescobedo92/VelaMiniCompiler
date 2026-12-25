using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// Gives each iteration of a loop the collection of the iteration before, as if it were new. The compiler uses it for the
/// collections that no other part of the program can have.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class VelaReuse
{
    /// <summary>Returns an array whose elements are all zero.</summary>
    /// <param name="previous">The array of the iteration before, or null in the first one.</param>
    /// <param name="length">The number of elements.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaArray<T> Array<T>(VelaArray<T>? previous, int length)
        where T : unmanaged
    {
        if (previous is null || previous.Length != length)
        {
            return new VelaArray<T>(length);
        }

        previous.Storage.AsSpan().Clear();
        return previous;
    }

    /// <summary>Returns an empty list.</summary>
    /// <param name="previous">The list of the iteration before, or null in the first one.</param>
    /// <param name="capacity">How many elements have to fit before the list grows.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaVector<T> List<T>(VelaVector<T>? previous, int capacity = 0)
        where T : unmanaged
    {
        if (previous is null)
        {
            return new VelaVector<T>(capacity);
        }

        previous.Clear();
        if (capacity > previous.Capacity)
        {
            previous.Reserve(capacity);
        }

        return previous;
    }
}
