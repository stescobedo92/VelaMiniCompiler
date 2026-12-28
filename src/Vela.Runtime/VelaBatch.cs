using System.Buffers;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Vela.Runtime;

/// <summary>
/// Supports loops that change the numbers of objects and check the results of many iterations at once. The loop saves each
/// object before it changes it. If a result is not finite, it puts the objects back as they were, and the normal loop
/// repeats those iterations and reports the failure in its place. A loop that only adds numbers saves nothing, because it works
/// with copies of its variables.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class VelaBatch
{
    // The most elements of an array that a thread keeps while it exists: 32 KB of numbers of 64 bits.
    private const int MaximumOfThread = 4096;

    /// <summary>How many steps of its inner loops a batch does before it ends, so that a failure is reported soon.</summary>
    public const long MaximumWork = 1 << 20;

    /// <summary>
    /// The steps that one iteration can have, as when each one of the most objects that a loop can save uses all of them. With
    /// more, a failure in the first steps would take seconds to arrive, so the loop checks each result.
    /// </summary>
    public const long LargestWork = (long)MaximumObjects * MaximumObjects;

    private const int Iterations = 64;

    // With fewer iterations, getting the memory costs more than the checks.
    private const int LeastIterations = 32;

    // The memory for the marks of the objects has to be cleared, which costs nothing up to the first of these sizes.
    private const int FewObjects = 4096;
    private const int MaximumObjects = 16384;

    // Saving an object and testing it at the end costs as much as the checks of this number of steps.
    private const int StepsOfObject = 8;

    // With less than this in each iteration, the loop around the steps costs more than their checks.
    private const int LeastSteps = 4;

    // With fewer numbers, calling the function that adds them costs as much as the tests that it does not do.
    private const int LeastNumbersOfSum = 12;

    /// <summary>Tells whether a sum has enough numbers to test them together.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsLongSum(int count) => count >= LeastNumbersOfSum;

    /// <summary>Tells whether to test together the numbers of a sum that calls a method of an interface to get each one.</summary>
    /// <remarks>
    /// The JIT compiler starts with slow code, which counts the classes that a call finds, to call their methods directly
    /// afterwards. A function only for the sum would start again, and take longer than the tests that it does not do.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsLongSumOfCalls(int count) => !RuntimeFeature.IsDynamicCodeCompiled && IsLongSum(count);

    /// <summary>Tells whether a loop has enough iterations.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsLong(int start, int end) => Vector128.IsHardwareAccelerated && (long)end - start >= LeastIterations;

    /// <inheritdoc cref="IsLong(int, int)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsLong(long start, long end) => Vector128.IsHardwareAccelerated && start < end && (ulong)end - (ulong)start >= LeastIterations;

    /// <summary>Tells whether a number of steps of the inner loops is worth saving this number of objects.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsWorth(long steps, int objects) => steps >= LeastSteps && steps >= (long)objects * StepsOfObject;

    /// <summary>Tells whether a loop can save the objects of a list with this number of elements.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool CanSave(int objects, long start, long end) =>
        objects > 0 && (objects <= FewObjects || (objects <= MaximumObjects && (ulong)end - (ulong)start >= (ulong)objects / Iterations));

    /// <summary>Gets the end of a batch.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int End(int start, int end) => (long)end - start <= Iterations ? end : start + Iterations;

    /// <inheritdoc cref="End(int, int)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long End(long start, long end) => (ulong)end - (ulong)start <= Iterations ? end : start + Iterations;

    /// <summary>Gets a mark for each object, all of them clear.</summary>
    public static byte[] Marks(int objects)
    {
        var marks = ArrayPool<byte>.Shared.Rent(objects);
        marks.AsSpan(0, objects).Clear();
        return marks;
    }

    /// <summary>Gets places for <paramref name="count"/> values, which can have anything.</summary>
    public static T[] Rent<T>(int count) where T : unmanaged => ArrayPool<T>.Shared.Rent(count);

    /// <summary>Gets places for the old values of <paramref name="count"/> elements, which can have anything.</summary>
    /// <remarks>
    /// The next call of the same thread gets the same places, so nothing else can ask for them before their work ends. With few
    /// elements, <see cref="Rent"/> and <see cref="Return"/> take longer than the work.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T[] Saved<T>(int count) where T : unmanaged
    {
        var values = OfThread<T>.Values;
        return values is not null && values.Length >= count ? values : OfThread<T>.Other(count);
    }

    /// <summary>Gives back what <see cref="Saved"/> gave.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Release<T>(T[] values) where T : unmanaged
    {
        if (values.Length > MaximumOfThread)
        {
            Return(values);
        }
    }

    /// <summary>Gives back what <see cref="Marks"/> or <see cref="Rent"/> gave.</summary>
    public static void Return<T>(T[] values) where T : unmanaged => ArrayPool<T>.Shared.Return(values);

    /// <summary>Gets the first mark.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref byte First(byte[] marks) => ref MemoryMarshal.GetArrayDataReference(marks);

    /// <summary>Marks an object, whose index is right, and tells whether it had no mark.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsNew(ref byte marks, int index)
    {
        ref var mark = ref Unsafe.Add(ref marks, index);
        if (mark != 0)
        {
            return false;
        }

        mark = 1;
        return true;
    }

    /// <summary>Tells whether the second of two fields of an object comes right after the first one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreTogether(in double first, in double second) =>
        Unsafe.AreSame(in Unsafe.Add(ref Unsafe.AsRef(in first), 1), in second);

    /// <summary>Gets the distance that <see cref="Load"/> and <see cref="Store"/> add to an address, which is zero.</summary>
    /// <remarks>
    /// The JIT compiler takes an access through the address of a field as a promise that no other field is used. It would move
    /// the reads of the second field to before the loop that writes both. With a distance that it does not know, which is why
    /// this method is not expanded, the address can be the one of any field.
    /// </remarks>
    /// <param name="first">A field for which <see cref="AreTogether"/> is true.</param>
    /// <param name="second">The field after it.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static nint Shift(in double first, in double second) => Unsafe.ByteOffset(in first, in second) - sizeof(double);

    /// <summary>Reads two fields for which <see cref="AreTogether"/> is true.</summary>
    /// <param name="first">The first field.</param>
    /// <param name="shift">What <see cref="Shift"/> gives.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<double> Load(in double first, nint shift) =>
        Vector128.LoadUnsafe(in Unsafe.AddByteOffset(ref Unsafe.AsRef(in first), shift));

    /// <summary>Writes two fields for which <see cref="AreTogether"/> is true.</summary>
    /// <param name="first">The first field.</param>
    /// <param name="shift">What <see cref="Shift"/> gives.</param>
    /// <param name="values">The values of both fields.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Store(ref double first, nint shift, Vector128<double> values) => values.StoreUnsafe(ref Unsafe.AddByteOffset(ref first, shift));

    /// <summary>Gets a vector with a number twice.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<double> Both(double value) => Vector128.Create(value);

    /// <summary>Gets the first number of a vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Low(Vector128<double> values) => values.ToScalar();

    /// <summary>Gets the second number of a vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double High(Vector128<double> values) => values.GetElement(1);

    private static class OfThread<T> where T : unmanaged
    {
        [ThreadStatic]
        private static T[]? s_values;

        public static T[]? Values => s_values;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static T[] Other(int count) => count > MaximumOfThread ? Rent<T>(count) : s_values = new T[count > MaximumOfThread / 16 ? MaximumOfThread : MaximumOfThread / 16];
    }
}
