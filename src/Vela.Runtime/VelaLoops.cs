using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Vela.Runtime;

/// <summary>Supports loops that check their indexes once, and the ones that compute several elements at the same time.</summary>
/// <remarks>
/// A loop that computes several elements runs before the normal one and does part of its work. It checks the first and the
/// last index of each collection once, and it stores a block of results only if all of them are finite. Otherwise it stops,
/// and the normal loop continues from there and reports the failure.
/// </remarks>
public static class VelaLoops
{
    // How many iterations run between two tests of the elements that all of them change.
    private const int JoinedIterations = 64;

    // How many additions there are at most between two tests, unless four iterations have more.
    private const int JoinedWork = 1 << 22;

    // A loop that joins iterations keeps a copy of the elements that it changes, which should not use much memory.
    private const int MaximumJoinedElements = 1 << 20;

    /// <summary>Tells whether a loop has at least one block of <paramref name="vectors"/> vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsLong<T>(long count, int vectors) where T : struct => Vector.IsHardwareAccelerated && count >= (long)vectors * Vector<T>.Count;

    /// <summary>Tells whether a number computed with 64 bits can be an index. One that overflowed an Int cannot.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsIndex(long value) => (ulong)value < (ulong)Array.MaxLength;

    /// <summary>Tells whether a number computed with 64 bits fits in an Int.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsInt(long value) => (int)value == value;

    /// <summary>Gets the lowest number that is not the excluded one, when no lower one than <paramref name="first"/> is possible.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long FirstAfter(long first, long excluded) => first == excluded ? first + 1 : first;

    /// <summary>Gets the highest number that is not the excluded one, when no higher one than <paramref name="last"/> is possible.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long LastBefore(long last, long excluded) => last == excluded ? last - 1 : last;

    /// <summary>Gets a reference to an element that exists, or to the place of the first one when the index is zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref T Element<T>(T[] items, long index) => ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(items), (nint)index);

    /// <summary>Gets the elements that a loop uses, or nothing if one of its indexes is wrong.</summary>
    /// <param name="array">The array, or null when it was not found.</param>
    /// <param name="first">The index of the first iteration.</param>
    /// <param name="last">The index of the last iteration.</param>
    /// <param name="count">The number of iterations.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Span<T> Window<T>(VelaArray<T>? array, long first, long last, long count) where T : struct =>
        array is null ? default : Window(array.Items, first, last, count);

    /// <inheritdoc cref="Window{T}(VelaArray{T}, long, long, long)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Span<T> Window<T>(VelaVector<T>? array, long first, long last, long count) where T : struct =>
        array is null ? default : Window(array.Items, first, last, count);

    /// <inheritdoc cref="Window{T}(VelaArray{T}, long, long, long)"/>
    /// <param name="items">The elements of the array.</param>
    /// <param name="first">The index of the first iteration.</param>
    /// <param name="last">The index of the last iteration.</param>
    /// <param name="count">The number of iterations.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Span<T> Window<T>(T[] items, long first, long last, long count) where T : struct => Window(items.AsSpan(), first, last, count);

    /// <summary>Gets the elements of a row, or none if it is missing.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T[] Items<T>(VelaArray<T>? row) where T : struct => row is null ? [] : row.Storage;

    /// <summary>Gets a collection that is an element of another one, or null if the index is wrong.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T? Row<T>(VelaArray<T> rows, long index) where T : class
    {
        var items = rows.Items;
        return (ulong)index < (ulong)items.Length ? items[(int)index] : null;
    }

    /// <inheritdoc cref="Row{T}(VelaArray{T}, long)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T? Row<T>(VelaVector<T> rows, long index) where T : class
    {
        var items = rows.Items;
        return (ulong)index < (ulong)items.Length ? items[(int)index] : null;
    }

    /// <summary>
    /// Tells whether no iteration reads what an earlier one wrote: the two collections are different, or each iteration
    /// reads and writes the same element.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreIndependent<T>(Span<T> written, Span<T> read) where T : struct => !written.Overlaps(read, out var offset) || offset == 0;

    /// <summary>
    /// Tells whether no iteration reads what an earlier one wrote in the same collection. It needs no window, so a loop that
    /// cannot use vectors knows it soon. An index that is not one of the collection can give any answer.
    /// </summary>
    /// <param name="written">The index that the first iteration writes.</param>
    /// <param name="read">The index that the first iteration reads.</param>
    /// <param name="count">The number of iterations.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreIndependent(long written, long read, long count)
    {
        var distance = written - read;
        return distance == 0 || distance >= count || distance <= -count;
    }

    /// <summary>Tells whether no iteration writes the element that all of them read.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreApart<T>(Span<T> written, Span<T> read) where T : struct => !written.Overlaps(read);

    /// <summary>Gets the first element of a window, which is not empty.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref T Start<T>(Span<T> window) where T : struct => ref MemoryMarshal.GetReference(window);

    /// <summary>Reads a vector of a block.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector<T> Load<T>(ref T start, nint position, int vector) where T : struct =>
        Vector.LoadUnsafe(ref start, (nuint)(position + (vector * Vector<T>.Count)));

    /// <summary>Writes a vector of a block.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Store<T>(Vector<T> value, ref T start, nint position, int vector) where T : struct =>
        value.StoreUnsafe(ref start, (nuint)(position + (vector * Vector<T>.Count)));

    /// <summary>Tells whether a loop has iterations to join, and each one has enough elements.</summary>
    /// <param name="start">The first value of the loop.</param>
    /// <param name="end">The end of the loop, which is not part of it.</param>
    /// <param name="count">The number of elements that each iteration changes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool CanJoin<T>(int start, int end, long count) where T : struct => IsLong<T>(count, 4) && count <= MaximumJoinedElements && (long)end - start >= 4;

    /// <summary>Tells whether the iterations of a loop have enough elements for a block of vectors.</summary>
    /// <param name="start">The first value of the loop.</param>
    /// <param name="end">The end of the loop, which is not part of it.</param>
    /// <param name="count">The number of elements that each iteration changes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasRows<T>(int start, int end, long count) where T : struct => IsLong<T>(count, 4) && start < end;

    /// <summary>Gets the end of the next iterations that run in groups of four before a test.</summary>
    /// <param name="start">The first value, which is at least four iterations before <paramref name="end"/>.</param>
    /// <param name="end">The end of the loop, which is not part of it.</param>
    /// <param name="count">The number of elements that each iteration changes.</param>
    public static int JoinedEnd(int start, int end, long count) =>
        start + (int)(Math.Min((long)end - start, Math.Clamp(JoinedWork / count, 4, JoinedIterations)) & ~3L);

    /// <summary>Notes that a loop has changed the elements of a list, so that another one that is reading it notices.</summary>
    public static void NoteChange<T>(VelaVector<T>? list) => list?.NoteChange();

    /// <summary>Tells whether all the elements of a window are finite numbers.</summary>
    public static bool AreFinite<T>(Span<T> window) where T : struct, INumberBase<T>
    {
        ref var start = ref MemoryMarshal.GetReference(window);
        var tests = Vector<T>.Zero;
        nint position = 0;
        for (; position <= window.Length - (2 * Vector<T>.Count); position += 2 * Vector<T>.Count)
        {
            tests |= Test(Load(ref start, position, 0)) | Test(Load(ref start, position, 1));
        }

        for (; position < window.Length; position++)
        {
            if (!T.IsFinite(Unsafe.Add(ref start, position)))
            {
                return false;
            }
        }

        return tests == Vector<T>.Zero;
    }

    /// <summary>Gets all the elements of a collection, or nothing when there is no collection.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Span<T> All<T>(VelaArray<T>? array) where T : struct => array is null ? default : array.Items;

    /// <inheritdoc cref="All{T}(VelaArray{T})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Span<T> All<T>(VelaVector<T>? array) where T : struct => array is null ? default : array.Items;

    /// <summary>Reads an element, or gives NaN when there is no element or no collection.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Read<T>(VelaArray<T>? array, long index) where T : struct, IFloatingPointIeee754<T> => Read(All(array), index);

    /// <inheritdoc cref="Read{T}(VelaArray{T}, long)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Read<T>(VelaVector<T>? array, long index) where T : struct, IFloatingPointIeee754<T> => Read(All(array), index);

    /// <summary>Gets one of the elements of a window that no block has.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref T At<T>(ref T start, nint position) where T : struct => ref Unsafe.Add(ref start, position);

    /// <summary>Gives zero for each finite number, and NaN for the others.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector<T> Test<T>(Vector<T> value) where T : struct => value - value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T Read<T>(Span<T> items, long index) where T : struct, IFloatingPointIeee754<T> =>
        (ulong)index < (ulong)items.Length ? items[(int)index] : T.NaN;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Span<T> Window<T>(Span<T> items, long first, long last, long count) where T : struct =>
        (ulong)first < (ulong)items.Length && (ulong)last < (ulong)items.Length && last - first == count - 1
            ? MemoryMarshal.CreateSpan(ref Unsafe.Add(ref MemoryMarshal.GetReference(items), (nint)first), (int)count)
            : default;
}
