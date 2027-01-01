using System.Runtime.CompilerServices;

namespace Vela.Runtime;

#pragma warning disable CS1591 // The operations repeat those of VelaNumeric, which the language contract documents.

/// <summary>Reads elements for arithmetic that is verified once, after several operations.</summary>
/// <remarks>
/// A missing element is NaN, which every later operation keeps. The verification then fails, and the program runs the
/// checked operations of <see cref="VelaReplay"/>, which report the wrong index with its source location.
/// </remarks>
public static class VelaElements
{
    /// <summary>Returns an intermediate index, or one that no later addition can make valid if it does not fit in an Int.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Exact(long index) => (int)index == index ? index : 1L << 40;

    /// <summary>Returns the product of two intermediate indexes, or what <see cref="Exact"/> returns if one of them does not fit in an Int.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Multiply(long left, long right) => (int)left == left && (int)right == right ? left * right : 1L << 40;

    /// <summary>Keeps the value of an operand, for the repetition that reports a failure.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Keep<T>(T value, out T kept) => kept = value;

    /// <summary>Changes a field of a struct in the place where it is. The value is computed before the place.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Put<T>(T value, ref T place) => place = value;

    /// <summary>Changes an element of a list and returns its new value, for an assignment inside another expression.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Put<T>(VelaVector<T> list, int index, T value, string location)
    {
        list.Set(index, value, location);
        return value;
    }

    /// <summary>Changes an element of an array and returns its new value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Put<T>(VelaArray<T> array, int index, T value, string location)
    {
        array.Set(index, value, location);
        return value;
    }

    /// <summary>Changes an element of an array whose elements are in a variable, and returns its new value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Put<T>(T[] items, int index, T value, string location)
        where T : struct
    {
        Set(items, index, value, location);
        return value;
    }

    /// <summary>Changes an element of an array that only its function uses, and returns its new value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Put(VelaLocalInts items, int index, int value, string location)
    {
        items.Set(index, value, location);
        return value;
    }

    /// <summary>Changes a packed flag and returns its new value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Put(VelaPackedFlags flags, int index, bool value, string location)
    {
        flags.Set(index, value, location);
        return value;
    }

    /// <summary>Gets an element of an array whose elements are in a variable.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Get<T>(T[] items, int index, string location)
        where T : struct
    {
        if ((uint)index >= (uint)items.Length)
        {
            VelaGuards.ThrowIndexOutOfRange(index, items.Length, location);
        }

        return items[index];
    }

    /// <summary>Sets an element of an array whose elements are in a variable.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Set<T>(T[] items, int index, T value, string location)
        where T : struct
    {
        if ((uint)index >= (uint)items.Length)
        {
            VelaGuards.ThrowIndexOutOfRange(index, items.Length, location);
        }

        items[index] = value;
    }

    /// <summary>Changes the array of a variable together with the variable that has its elements.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VelaArray<T> Assign<T>(out VelaArray<T> variable, out T[] items, VelaArray<T> value)
        where T : struct
    {
        items = value.Storage;
        return variable = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Read(double[] items, int index) => (uint)index < (uint)items.Length ? items[index] : double.NaN;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Read(double[] items, long index) => (ulong)index < (ulong)items.Length ? items[(int)index] : double.NaN;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Read(float[] items, int index) => (uint)index < (uint)items.Length ? items[index] : float.NaN;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Read(float[] items, long index) => (ulong)index < (ulong)items.Length ? items[(int)index] : float.NaN;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Read(VelaArray<double> array, int index)
    {
        var items = array.Storage;
        return (uint)index < (uint)items.Length ? items[index] : double.NaN;
    }

    // An index of 64 bits is exact, so a product that does not fit in an Int is a missing element too.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Read(VelaArray<double> array, long index)
    {
        var items = array.Storage;
        return (ulong)index < (ulong)items.Length ? items[(int)index] : double.NaN;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Read(VelaArray<float> array, int index)
    {
        var items = array.Storage;
        return (uint)index < (uint)items.Length ? items[index] : float.NaN;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Read(VelaArray<float> array, long index)
    {
        var items = array.Storage;
        return (ulong)index < (ulong)items.Length ? items[(int)index] : float.NaN;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Read(VelaVector<double> vector, int index)
    {
        var items = vector.Storage;
        return (uint)index < (uint)vector.Count && (uint)index < (uint)items.Length ? items[index] : double.NaN;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Read(VelaVector<double> vector, long index)
    {
        var items = vector.Storage;
        return (ulong)index < (ulong)vector.Count && (ulong)index < (ulong)items.Length ? items[(int)index] : double.NaN;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Read(VelaVector<float> vector, int index)
    {
        var items = vector.Storage;
        return (uint)index < (uint)vector.Count && (uint)index < (uint)items.Length ? items[index] : float.NaN;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Read(VelaVector<float> vector, long index)
    {
        var items = vector.Storage;
        return (ulong)index < (ulong)vector.Count && (ulong)index < (ulong)items.Length ? items[(int)index] : float.NaN;
    }
}

/// <summary>Repeats, one checked operation at a time, arithmetic whose result was not finite.</summary>
/// <remarks>
/// Generated code reaches these methods only to report a failure. They stay out of line, so that the block that calls
/// them is a straight sequence of calls that ends in a throw, which .NET keeps away from the code that runs.
/// </remarks>
public static class VelaReplay
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Add(int left, int right, string location) => VelaNumeric.Add(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Subtract(int left, int right, string location) => VelaNumeric.Subtract(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Multiply(int left, int right, string location) => VelaNumeric.Multiply(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Divide(int left, int right, string location) => VelaNumeric.Divide(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Remainder(int left, int right, string location) => VelaNumeric.Remainder(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long Add(long left, long right, string location) => VelaNumeric.Add(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long Subtract(long left, long right, string location) => VelaNumeric.Subtract(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long Multiply(long left, long right, string location) => VelaNumeric.Multiply(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long Divide(long left, long right, string location) => VelaNumeric.Divide(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long Remainder(long left, long right, string location) => VelaNumeric.Remainder(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static float Add(float left, float right, string location) => VelaNumeric.Add(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static float Subtract(float left, float right, string location) => VelaNumeric.Subtract(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static float Multiply(float left, float right, string location) => VelaNumeric.Multiply(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static float Divide(float left, float right, string location) => VelaNumeric.Divide(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static float Remainder(float left, float right, string location) => VelaNumeric.Remainder(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static float Negate(float value, string location) => VelaNumeric.Negate(value, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static double Add(double left, double right, string location) => VelaNumeric.Add(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static double Subtract(double left, double right, string location) => VelaNumeric.Subtract(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static double Multiply(double left, double right, string location) => VelaNumeric.Multiply(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static double Divide(double left, double right, string location) => VelaNumeric.Divide(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static double Remainder(double left, double right, string location) => VelaNumeric.Remainder(left, right, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static double Negate(double value, string location) => VelaNumeric.Negate(value, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static double Sqrt(double value, string location) => VelaMath.Sqrt(value, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static double ToDouble(float value, string location) => VelaNumeric.ToDouble(value, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static float ToFloat(double value, string location) => VelaNumeric.ToFloat(value, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static T Get<T>(VelaArray<T> array, int index, string location) => array.Get(index, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static T Get<T>(VelaVector<T> vector, int index, string location) => vector.Get(index, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Set<T>(VelaArray<T> array, int index, T value, string location) => array.Set(index, value, location);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Set<T>(VelaVector<T> vector, int index, T value, string location) => vector.Set(index, value, location);

    /// <summary>
    /// Creates the failure for the end of a replay. A replay reports its own failure before, unless another thread
    /// changed the operands in between.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Exception Failure(string location) => new VelaOverflowException("arithmetic", location);

    /// <inheritdoc cref="Failure(string)"/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Exception Failure(double replayed, string location)
    {
        _ = replayed;
        return Failure(location);
    }
}

#pragma warning restore CS1591
