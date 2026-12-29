using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Vela.Runtime;

/// <summary>
/// Supports loops that choose what several elements keep at the same time, such as <c>if x &lt; best[i] { best[i] = x; }</c>.
/// </summary>
/// <remarks>
/// Such a loop runs before the normal one and does part of its work. It stops before the first block in which an operation
/// fails, without changing anything, and the normal loop continues from there and reports the failure.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class VelaChoices
{
    // An element that was written so many iterations before is in the cache. The one of a shorter distance may still be on its
    // way there, and a vector only takes it from the way when the same block wrote all of it.
    private const int SettledDistance = 16;
    private const int LeastDistance = 8;

    /// <summary>Tells whether a loop has enough iterations to do some of them in blocks.</summary>
    /// <param name="count">The number of iterations.</param>
    /// <param name="least">The number of iterations that pay for what goes before the first block.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasBlocks<T>(long count, int least) where T : struct => Vector.IsHardwareAccelerated && count >= Math.Max(least, Vector<T>.Count);

    /// <summary>
    /// Gets how many iterations can run together when each one reads an element of <paramref name="read"/> and writes one of
    /// <paramref name="written"/>. A block reads all its elements before it writes any.
    /// </summary>
    /// <param name="written">The elements that the loop writes, in the order of their indexes.</param>
    /// <param name="read">The elements that it reads, in the same order.</param>
    /// <param name="isForward">Whether the indexes grow in each iteration.</param>
    /// <param name="isAfter">Whether an iteration can read an element after it has written the other one.</param>
    /// <returns>
    /// A number of iterations. It is 0 when an iteration reads the element that it has just written, and also when the elements
    /// are so close that the blocks would wait for each other, which is slower than the normal loop.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Distance<T>(Span<T> written, Span<T> read, bool isForward, bool isAfter) where T : struct
    {
        if (!written.Overlaps(read, out var offset))
        {
            return long.MaxValue;
        }

        // An element that a later iteration writes still has its old value.
        long ahead = isForward ? offset : -offset;
        if (ahead > 0 || (ahead == 0 && !isAfter))
        {
            return long.MaxValue;
        }

        return AreFar<T>(ahead) ? -ahead : 0;
    }

    /// <summary>
    /// Tells whether the blocks can read an element that another iteration writes, without waiting for it.
    /// </summary>
    /// <param name="ahead">How many iterations later the element is written, which is negative when it was written before.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreFar<T>(long ahead) where T : struct =>
        ahead >= 0 || ahead < -SettledDistance || (ahead <= -LeastDistance && ahead % Vector<T>.Count == 0);

    /// <summary>Gets how many iterations can run together when an iteration can write what any other one uses.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Distance<T>(Span<T> written, Span<T> other) where T : struct => written.Overlaps(other) ? 0 : long.MaxValue;

    /// <summary>Gets the index of an element among the ones that a loop writes, or a negative number when it is not there.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static nint PlaceOf<T>(Span<T> written, Span<T> element) where T : struct => written.Overlaps(element, out var offset) ? offset : nint.MinValue / 2;

    /// <summary>Tells whether a vector has another value for an element that all the iterations read.</summary>
    /// <param name="values">The values that the elements are going to have.</param>
    /// <param name="old">The value that the iterations have read, repeated.</param>
    /// <param name="place">The index of the element in the block.</param>
    /// <param name="vector">The vector of the block.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Changes<T>(Vector<T> values, Vector<T> old, nint place, int vector) where T : struct
    {
        var index = place - ((nint)vector * Vector<T>.Count);
        if ((nuint)index >= (nuint)Vector<T>.Count)
        {
            return false;
        }

        // The bits tell apart the two zeros of real numbers.
        var bytes = Unsafe.SizeOf<T>();
        var differences = Vector.AsVectorByte(values) ^ Vector.AsVectorByte(old);
        ref var element = ref Unsafe.Add(ref Unsafe.As<Vector<byte>, byte>(ref differences), index * bytes);
        return bytes == sizeof(int) ? Unsafe.ReadUnaligned<int>(ref element) != 0 : Unsafe.ReadUnaligned<long>(ref element) != 0;
    }

    /// <summary>Gets the last position where a block of some vectors can start, or -1 when so many iterations cannot run together.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static nint LastBlock<T>(long count, long distance, int vectors) where T : struct
    {
        var size = (long)vectors * Vector<T>.Count;
        return distance >= size && count >= size ? (nint)(count - size) : -1;
    }

    /// <summary>Gives a negative number in each element where a sum of whole numbers has overflowed.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector<T> SumFailures<T>(Vector<T> left, Vector<T> right, Vector<T> sum) where T : struct => (left ^ sum) & (right ^ sum);

    /// <summary>Gives a negative number in each element where a difference of whole numbers has overflowed.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector<T> DifferenceFailures<T>(Vector<T> left, Vector<T> right, Vector<T> difference) where T : struct => (left ^ right) & (left ^ difference);

    /// <summary>Tells whether an operation has failed. The tests are negative for whole numbers, and NaN for real ones.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HaveFailed<T>(Vector<T> tests) where T : struct => typeof(T) == typeof(int) || typeof(T) == typeof(long)
        ? Vector.LessThanAny(tests, Vector<T>.Zero)
        : tests != Vector<T>.Zero;

    /// <summary>Gets whether one instruction can write only the chosen elements of a vector.</summary>
    public static bool HasChosenStores
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Avx2.IsSupported && Vector<byte>.Count == Vector256<byte>.Count;
    }

    /// <summary>
    /// Writes the chosen elements of a vector, and leaves the other ones as they are. It needs <see cref="HasChosenStores"/>.
    /// </summary>
    /// <param name="mask">All the bits of the chosen elements, and none of the others.</param>
    /// <param name="values">The values.</param>
    /// <param name="start">The first element of the window, which cannot move.</param>
    /// <param name="position">The first element of the block.</param>
    /// <param name="vector">The vector of the block.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe void StoreChosen<T>(Vector<T> mask, Vector<T> values, T* start, nint position, int vector) where T : unmanaged
    {
        var place = start + position + ((nint)vector * Vector<T>.Count);
        if (sizeof(T) == sizeof(int))
        {
            Avx2.MaskStore((int*)place, mask.AsVector256().AsInt32(), values.AsVector256().AsInt32());
        }
        else
        {
            Avx2.MaskStore((long*)place, mask.AsVector256().AsInt64(), values.AsVector256().AsInt64());
        }
    }

    /// <summary>Gets a bit for each element of a vector, which is set in the chosen ones.</summary>
    /// <param name="mask">All the bits of the chosen elements, and none of the others.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Chosen<T>(Vector<T> mask) where T : struct => Vector<byte>.Count == Vector256<byte>.Count
        ? mask.AsVector256().ExtractMostSignificantBits()
        : Vector<byte>.Count == Vector128<byte>.Count ? mask.AsVector128().ExtractMostSignificantBits() : (uint)mask.AsVector512().ExtractMostSignificantBits();

    /// <summary>Tells whether all the elements of a vector are chosen.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreAll<T>(uint chosen) where T : struct => chosen == (1U << Vector<T>.Count) - 1;

    /// <summary>Gets the index in a vector of the first of its chosen elements.</summary>
    /// <param name="chosen">A bit for each element, which is set in the chosen ones. There has to be some.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static nint First(uint chosen) => (nint)(uint)BitOperations.TrailingZeroCount(chosen);

    /// <summary>Reads an element of a vector that is in memory. The index has to be one of the vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Element<T>(ref Vector<T> values, nint index) where T : struct => Unsafe.Add(ref Unsafe.As<Vector<T>, T>(ref values), index);

    /// <summary>Writes one of the elements that belong to a vector.</summary>
    /// <param name="value">The value.</param>
    /// <param name="start">The first element of the window.</param>
    /// <param name="position">The first element of the block.</param>
    /// <param name="vector">The vector of the block.</param>
    /// <param name="index">The index of the element in the vector.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StoreElement<T>(T value, ref T start, nint position, int vector, nint index) where T : struct =>
        Unsafe.Add(ref start, position + index + ((nint)vector * Vector<T>.Count)) = value;

    /// <summary>Notes that a loop has changed the elements of a list, so that another one that is reading it notices.</summary>
    public static void NoteChange<T>(VelaVector<T>? list) => list?.NoteChange();
}
