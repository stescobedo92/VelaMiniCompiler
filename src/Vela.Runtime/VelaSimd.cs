using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Vela.Runtime;

/// <summary>
/// Four numbers that one instruction computes. A computer without instructions of this size uses two of them, and every
/// computer gives the same result. A number can be infinite or undefined here. Every operation with it gives another one, so
/// its failure is not lost, and it is raised when the number leaves.
/// </summary>
public readonly struct VelaDouble4 : IEquatable<VelaDouble4>
{
    internal readonly Vector256<double> Values;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal VelaDouble4(Vector256<double> values) => Values = values;

    /// <summary>Adds each number to the one in the same position.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaDouble4 operator +(VelaDouble4 left, VelaDouble4 right) => new(left.Values + right.Values);

    /// <summary>Subtracts from each number the one in the same position.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaDouble4 operator -(VelaDouble4 left, VelaDouble4 right) => new(left.Values - right.Values);

    /// <summary>Multiplies each number by the one in the same position.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaDouble4 operator *(VelaDouble4 left, VelaDouble4 right) => new(left.Values * right.Values);

    /// <summary>Divides each number by the one in the same position. Dividing by infinity gives an undefined number and not zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaDouble4 operator /(VelaDouble4 left, VelaDouble4 right) => new((left.Values / right.Values) + VelaSimd.Missing(right.Values));

    /// <summary>Changes the sign of each number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaDouble4 operator -(VelaDouble4 value) => new(-value.Values);

    /// <summary>Tells whether the four numbers are equal.</summary>
    public static bool operator ==(VelaDouble4 left, VelaDouble4 right) => left.Equals(right);

    /// <summary>Tells whether a number is different.</summary>
    public static bool operator !=(VelaDouble4 left, VelaDouble4 right) => !left.Equals(right);

    /// <inheritdoc/>
    public bool Equals(VelaDouble4 other) => Values.Equals(other.Values);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is VelaDouble4 other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() =>
        VelaHash.Combine(VelaHash.Hash(Values[0]), VelaHash.Hash(Values[1]), VelaHash.Hash(Values[2]), VelaHash.Hash(Values[3]));

    /// <inheritdoc/>
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture, $"Double4({Values.GetElement(0)}, {Values.GetElement(1)}, {Values.GetElement(2)}, {Values.GetElement(3)})");
}

/// <summary>Four answers, one for each number of a <see cref="VelaDouble4"/>.</summary>
public readonly struct VelaMask4 : IEquatable<VelaMask4>
{
    // All the bits of an answer are the same.
    internal readonly Vector256<long> Values;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal VelaMask4(Vector256<long> values) => Values = values;

    /// <summary>Tells where both answers are true.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaMask4 operator &(VelaMask4 left, VelaMask4 right) => new(left.Values & right.Values);

    /// <summary>Tells where one of the answers is true, or both.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaMask4 operator |(VelaMask4 left, VelaMask4 right) => new(left.Values | right.Values);

    /// <summary>Changes the four answers.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaMask4 operator !(VelaMask4 value) => new(~value.Values);

    /// <summary>Tells whether the four answers are equal.</summary>
    public static bool operator ==(VelaMask4 left, VelaMask4 right) => left.Equals(right);

    /// <summary>Tells whether an answer is different.</summary>
    public static bool operator !=(VelaMask4 left, VelaMask4 right) => !left.Equals(right);

    /// <inheritdoc/>
    public bool Equals(VelaMask4 other) => Values.Equals(other.Values);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is VelaMask4 other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => VelaHash.Combine((int)Values[0], (int)Values[1], (int)Values[2], (int)Values[3]);

    /// <inheritdoc/>
    public override string ToString() => $"Mask4({At(0)}, {At(1)}, {At(2)}, {At(3)})";

    private string At(int position) => Values.GetElement(position) != 0 ? "True" : "False";
}

/// <summary>Provides the functions of <c>vela.core.simd</c> for numbers. The functions for bytes are in <see cref="VelaData"/>.</summary>
public static class VelaSimd
{
    private const int Count = 4;

    /// <summary>Gives four numbers.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaDouble4 Of(double first, double second, double third, double fourth) => new(Vector256.Create(first, second, third, fourth));

    /// <summary>Gives the same number four times.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaDouble4 Repeat(double value) => new(Vector256.Create(value));

    /// <summary>Reads four elements that are together.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaDouble4 Read(VelaArray<double> values, int start, string location) => Read(values.Items, start, location);

    /// <inheritdoc cref="Read(VelaArray{double}, int, string)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaDouble4 Read(VelaVector<double> values, int start, string location) => Read(values.Items, start, location);

    /// <summary>Changes four elements that are together. Nothing changes when a number is infinite or undefined.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Write(VelaArray<double> values, int start, VelaDouble4 value, string location) => Write(values.Items, start, value, location);

    /// <inheritdoc cref="Write(VelaArray{double}, int, VelaDouble4, string)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Write(VelaVector<double> values, int start, VelaDouble4 value, string location) => Write(values.Items, start, value, location);

    /// <summary>Gives one of the numbers.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Get(VelaDouble4 value, int position, string location)
    {
        if ((uint)position >= Count)
        {
            VelaGuards.ThrowIndexOutOfRange(position, Count, location);
        }

        return Finite(value.Values.GetElement(position), "get", location);
    }

    /// <summary>Adds the four numbers.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Sum(VelaDouble4 value, string location) => Finite(Total(value.Values), "sum", location);

    /// <summary>Multiplies each number by the one in the same position, and adds the results.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Dot(VelaDouble4 left, VelaDouble4 right, string location) => Finite(Total(left.Values * right.Values), "dot", location);

    /// <summary>Gives the smaller number of each position.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaDouble4 Min(VelaDouble4 left, VelaDouble4 right) => new(Vector256.MinNative(left.Values, right.Values) + (Missing(left.Values) + Missing(right.Values)));

    /// <summary>Gives the larger number of each position.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaDouble4 Max(VelaDouble4 left, VelaDouble4 right) => new(Vector256.MaxNative(left.Values, right.Values) + (Missing(left.Values) + Missing(right.Values)));

    /// <summary>Gives the numbers without their sign.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaDouble4 Abs(VelaDouble4 value) => new(Vector256.Abs(value.Values));

    /// <summary>Gives the square root of each number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaDouble4 Sqrt(VelaDouble4 value) => new(Vector256.Sqrt(value.Values));

    /// <summary>Gives the largest whole number that is not over each number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaDouble4 Floor(VelaDouble4 value) => new(Vector256.Floor(value.Values));

    /// <summary>Tells which numbers are smaller than the one in the same position.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaMask4 Less(VelaDouble4 left, VelaDouble4 right) => new(Vector256.LessThan(left.Values, right.Values).AsInt64());

    /// <summary>Tells which numbers are not over the one in the same position.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaMask4 LessOrEqual(VelaDouble4 left, VelaDouble4 right) => new(Vector256.LessThanOrEqual(left.Values, right.Values).AsInt64());

    /// <summary>Tells which numbers are equal to the one in the same position.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaMask4 Equal(VelaDouble4 left, VelaDouble4 right) => new(Vector256.Equals(left.Values, right.Values).AsInt64());

    /// <summary>Gives the number of <paramref name="chosen"/> where the answer is true, and the one of <paramref name="otherwise"/> in the other positions.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaDouble4 Select(VelaMask4 mask, VelaDouble4 chosen, VelaDouble4 otherwise) =>
        new(Vector256.ConditionalSelect(mask.Values.AsDouble(), chosen.Values, otherwise.Values));

    /// <summary>Tells whether one of the answers is true.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Any(VelaMask4 mask) => Bits(mask) != 0;

    /// <summary>Tells whether the four answers are true.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool All(VelaMask4 mask) => Bits(mask) == (1U << Count) - 1;

    /// <summary>Tells how many answers are true.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CountTrue(VelaMask4 mask) => BitOperations.PopCount(Bits(mask));

    /// <summary>Adds the elements of an array.</summary>
    public static double Sum(VelaArray<double> values, string location) => Sum(values.Items, location);

    /// <summary>Adds the elements of a list.</summary>
    public static double Sum(VelaVector<double> values, string location) => Sum(values.Items, location);

    /// <summary>Multiplies each element of an array by the one of the other in the same position, and adds the results.</summary>
    public static double Dot(VelaArray<double> left, VelaArray<double> right, string location) => Dot(left.Items, right.Items, location);

    /// <summary>Multiplies each element of a list by the one of the other in the same position, and adds the results.</summary>
    public static double Dot(VelaVector<double> left, VelaVector<double> right, string location) => Dot(left.Items, right.Items, location);

    /// <summary>Gives the smallest element of an array.</summary>
    public static Option<double> Smallest(VelaArray<double> values) => Smallest(values.Items);

    /// <summary>Gives the smallest element of a list.</summary>
    public static Option<double> Smallest(VelaVector<double> values) => Smallest(values.Items);

    /// <summary>Gives the largest element of an array.</summary>
    public static Option<double> Largest(VelaArray<double> values) => Largest(values.Items);

    /// <summary>Gives the largest element of a list.</summary>
    public static Option<double> Largest(VelaVector<double> values) => Largest(values.Items);

    /// <summary>
    /// Gives zero for each finite number, and an undefined one for the others. The sum with it keeps a failure that the
    /// operation would hide, and gives the same zero in the processors that choose between 0 and -0 in another way.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<double> Missing(Vector256<double> values) => values - values;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Bits(VelaMask4 mask) => mask.Values.ExtractMostSignificantBits();

    // The order of the sums is written here because the one of .NET depends on the processor.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Total(Vector256<double> values)
    {
        var pairs = values.GetLower() + values.GetUpper();
        return pairs.GetElement(0) + pairs.GetElement(1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Finite(double value, string operation, string location)
    {
        if (!VelaNumeric.IsFinite(value))
        {
            ThrowNotFinite(operation, location);
        }

        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Contains(int start, int length) => (long)(uint)start + Count <= length;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static VelaDouble4 Read(Span<double> items, int start, string location)
    {
        if (!Contains(start, items.Length))
        {
            ThrowMissing(start, items.Length, location);
        }

        return new(Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(items), (nuint)start));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Write(Span<double> items, int start, VelaDouble4 value, string location)
    {
        if (!Contains(start, items.Length))
        {
            ThrowMissing(start, items.Length, location);
        }

        if (!Vector256.EqualsAll(Missing(value.Values), Vector256<double>.Zero))
        {
            ThrowNotFinite("write", location);
        }

        value.Values.StoreUnsafe(ref MemoryMarshal.GetReference(items), (nuint)start);
    }

    private static double Sum(Span<double> items, string location)
    {
        // Each sum waits for the previous one, so four of them at the same time finish earlier.
        ref var start = ref MemoryMarshal.GetReference(items);
        var (first, second, third, fourth) = (Vector256<double>.Zero, Vector256<double>.Zero, Vector256<double>.Zero, Vector256<double>.Zero);
        var index = 0;
        for (; index <= items.Length - (4 * Count); index += 4 * Count)
        {
            first += Vector256.LoadUnsafe(ref start, (nuint)index);
            second += Vector256.LoadUnsafe(ref start, (nuint)(index + Count));
            third += Vector256.LoadUnsafe(ref start, (nuint)(index + (2 * Count)));
            fourth += Vector256.LoadUnsafe(ref start, (nuint)(index + (3 * Count)));
        }

        for (; index <= items.Length - Count; index += Count)
        {
            first += Vector256.LoadUnsafe(ref start, (nuint)index);
        }

        var total = Total(first + second + (third + fourth));
        foreach (var item in items[index..])
        {
            total += item;
        }

        return Finite(total, "sum", location);
    }

    private static double Dot(Span<double> left, Span<double> right, string location)
    {
        if (left.Length != right.Length)
        {
            throw new VelaIoException("dot requires two collections of equal length.", location);
        }

        ref var start = ref MemoryMarshal.GetReference(left);
        ref var other = ref MemoryMarshal.GetReference(right);
        var (first, second, third, fourth) = (Vector256<double>.Zero, Vector256<double>.Zero, Vector256<double>.Zero, Vector256<double>.Zero);
        var index = 0;
        for (; index <= left.Length - (4 * Count); index += 4 * Count)
        {
            first += Vector256.LoadUnsafe(ref start, (nuint)index) * Vector256.LoadUnsafe(ref other, (nuint)index);
            second += Vector256.LoadUnsafe(ref start, (nuint)(index + Count)) * Vector256.LoadUnsafe(ref other, (nuint)(index + Count));
            third += Vector256.LoadUnsafe(ref start, (nuint)(index + (2 * Count))) * Vector256.LoadUnsafe(ref other, (nuint)(index + (2 * Count)));
            fourth += Vector256.LoadUnsafe(ref start, (nuint)(index + (3 * Count))) * Vector256.LoadUnsafe(ref other, (nuint)(index + (3 * Count)));
        }

        for (; index <= left.Length - Count; index += Count)
        {
            first += Vector256.LoadUnsafe(ref start, (nuint)index) * Vector256.LoadUnsafe(ref other, (nuint)index);
        }

        var total = Total(first + second + (third + fourth));
        for (; index < left.Length; index++)
        {
            total += left[index] * right[index];
        }

        return Finite(total, "dot", location);
    }

    private static Option<double> Smallest(Span<double> items)
    {
        if (items.IsEmpty)
        {
            return Option.None<double>();
        }

        ref var start = ref MemoryMarshal.GetReference(items);
        var (first, second) = (Vector256.Create(items[0]), Vector256.Create(items[0]));
        var index = 0;
        for (; index <= items.Length - (2 * Count); index += 2 * Count)
        {
            first = Vector256.MinNative(first, Vector256.LoadUnsafe(ref start, (nuint)index));
            second = Vector256.MinNative(second, Vector256.LoadUnsafe(ref start, (nuint)(index + Count)));
        }

        // The sum with zero gives the same zero in every processor.
        var found = Vector256.MinNative(first, second) + Vector256<double>.Zero;
        var pairs = Vector128.MinNative(found.GetLower(), found.GetUpper());
        var smallest = Math.Min(pairs.GetElement(0), pairs.GetElement(1));
        foreach (var item in items[index..])
        {
            smallest = Math.Min(smallest, item);
        }

        return Option.Some(smallest);
    }

    private static Option<double> Largest(Span<double> items)
    {
        if (items.IsEmpty)
        {
            return Option.None<double>();
        }

        ref var start = ref MemoryMarshal.GetReference(items);
        var (first, second) = (Vector256.Create(items[0]), Vector256.Create(items[0]));
        var index = 0;
        for (; index <= items.Length - (2 * Count); index += 2 * Count)
        {
            first = Vector256.MaxNative(first, Vector256.LoadUnsafe(ref start, (nuint)index));
            second = Vector256.MaxNative(second, Vector256.LoadUnsafe(ref start, (nuint)(index + Count)));
        }

        // The sum with zero gives the same zero in every processor.
        var found = Vector256.MaxNative(first, second) + Vector256<double>.Zero;
        var pairs = Vector128.MaxNative(found.GetLower(), found.GetUpper());
        var largest = Math.Max(pairs.GetElement(0), pairs.GetElement(1));
        foreach (var item in items[index..])
        {
            largest = Math.Max(largest, item);
        }

        return Option.Some(largest);
    }

    // Names the first element that does not exist.
    [DoesNotReturn]
    private static void ThrowMissing(int start, int length, string location) =>
        VelaGuards.ThrowIndexOutOfRange(start < 0 ? start : Math.Max(start, length), length, location);

    [DoesNotReturn]
    private static void ThrowNotFinite(string operation, string location) =>
        throw new VelaArithmeticException($"{operation} of a number that is infinite or undefined", location);
}
