using System.Diagnostics.CodeAnalysis;

namespace Vela.Runtime;

public static partial class VelaHash
{
    /// <summary>
    /// Prepares the comparer of a type of tuple. The program calls it before it creates the first collection with these keys,
    /// because a native program cannot create the comparer from the type of the key. It always returns true.
    /// </summary>
    public static bool AddTuple<T1, T2>()
    {
        Tuples<(T1, T2)>.Comparer ??= new Comparer<T1, T2>();
        return true;
    }

    /// <inheritdoc cref="AddTuple{T1, T2}()" />
    public static bool AddTuple<T1, T2, T3>()
    {
        Tuples<(T1, T2, T3)>.Comparer ??= new Comparer<T1, T2, T3>();
        return true;
    }

    /// <inheritdoc cref="AddTuple{T1, T2}()" />
    public static bool AddTuple<T1, T2, T3, T4>()
    {
        Tuples<(T1, T2, T3, T4)>.Comparer ??= new Comparer<T1, T2, T3, T4>();
        return true;
    }

    /// <inheritdoc cref="AddTuple{T1, T2}()" />
    public static bool AddTuple<T1, T2, T3, T4, T5>()
    {
        Tuples<(T1, T2, T3, T4, T5)>.Comparer ??= new Comparer<T1, T2, T3, T4, T5>();
        return true;
    }

    /// <inheritdoc cref="AddTuple{T1, T2}()" />
    public static bool AddTuple<T1, T2, T3, T4, T5, T6>()
    {
        Tuples<(T1, T2, T3, T4, T5, T6)>.Comparer ??= new Comparer<T1, T2, T3, T4, T5, T6>();
        return true;
    }

    /// <inheritdoc cref="AddTuple{T1, T2}()" />
    public static bool AddTuple<T1, T2, T3, T4, T5, T6, T7>()
    {
        Tuples<(T1, T2, T3, T4, T5, T6, T7)>.Comparer ??= new Comparer<T1, T2, T3, T4, T5, T6, T7>();
        return true;
    }

    /// <inheritdoc cref="AddTuple{T1, T2}()" />
    public static bool AddTuple<T1, T2, T3, T4, T5, T6, T7, T8>()
    {
        Tuples<(T1, T2, T3, T4, T5, T6, T7, T8)>.Comparer ??= new Comparer<T1, T2, T3, T4, T5, T6, T7, T8>();
        return true;
    }

    private static class Tuples<TKey>
    {
        internal static IEqualityComparer<TKey>? Comparer;
    }

    /// <summary>The comparer of a tuple that the program did not prepare. It has to box the values.</summary>
    private sealed class AnyTuple<TKey> : IEqualityComparer<TKey>
    {
        public bool Equals(TKey? x, TKey? y) => EqualityComparer<TKey>.Default.Equals(x, y);

        public int GetHashCode([DisallowNull] TKey key) => HashAny(key);
    }

    private sealed class Comparer<T1, T2> : IEqualityComparer<(T1, T2)>
    {
        public bool Equals((T1, T2) x, (T1, T2) y) => x.Equals(y);

        public int GetHashCode((T1, T2) key) => Combine(Hash(key.Item1), Hash(key.Item2));
    }

    private sealed class Comparer<T1, T2, T3> : IEqualityComparer<(T1, T2, T3)>
    {
        public bool Equals((T1, T2, T3) x, (T1, T2, T3) y) => x.Equals(y);

        public int GetHashCode((T1, T2, T3) key) => Combine(Hash(key.Item1), Hash(key.Item2), Hash(key.Item3));
    }

    private sealed class Comparer<T1, T2, T3, T4> : IEqualityComparer<(T1, T2, T3, T4)>
    {
        public bool Equals((T1, T2, T3, T4) x, (T1, T2, T3, T4) y) => x.Equals(y);

        public int GetHashCode((T1, T2, T3, T4) key) =>
            Combine(Hash(key.Item1), Hash(key.Item2), Hash(key.Item3), Hash(key.Item4));
    }

    private sealed class Comparer<T1, T2, T3, T4, T5> : IEqualityComparer<(T1, T2, T3, T4, T5)>
    {
        public bool Equals((T1, T2, T3, T4, T5) x, (T1, T2, T3, T4, T5) y) => x.Equals(y);

        public int GetHashCode((T1, T2, T3, T4, T5) key) =>
            Combine(Combine(Hash(key.Item1), Hash(key.Item2), Hash(key.Item3), Hash(key.Item4)), Hash(key.Item5));
    }

    private sealed class Comparer<T1, T2, T3, T4, T5, T6> : IEqualityComparer<(T1, T2, T3, T4, T5, T6)>
    {
        public bool Equals((T1, T2, T3, T4, T5, T6) x, (T1, T2, T3, T4, T5, T6) y) => x.Equals(y);

        public int GetHashCode((T1, T2, T3, T4, T5, T6) key) =>
            Combine(Combine(Hash(key.Item1), Hash(key.Item2), Hash(key.Item3), Hash(key.Item4)), Hash(key.Item5), Hash(key.Item6));
    }

    private sealed class Comparer<T1, T2, T3, T4, T5, T6, T7> : IEqualityComparer<(T1, T2, T3, T4, T5, T6, T7)>
    {
        public bool Equals((T1, T2, T3, T4, T5, T6, T7) x, (T1, T2, T3, T4, T5, T6, T7) y) => x.Equals(y);

        public int GetHashCode((T1, T2, T3, T4, T5, T6, T7) key) =>
            Combine(Combine(Hash(key.Item1), Hash(key.Item2), Hash(key.Item3), Hash(key.Item4)), Hash(key.Item5), Hash(key.Item6), Hash(key.Item7));
    }

    private sealed class Comparer<T1, T2, T3, T4, T5, T6, T7, T8> : IEqualityComparer<(T1, T2, T3, T4, T5, T6, T7, T8)>
    {
        public bool Equals((T1, T2, T3, T4, T5, T6, T7, T8) x, (T1, T2, T3, T4, T5, T6, T7, T8) y) => x.Equals(y);

        public int GetHashCode((T1, T2, T3, T4, T5, T6, T7, T8) key) =>
            Combine(Combine(Combine(Hash(key.Item1), Hash(key.Item2), Hash(key.Item3), Hash(key.Item4)), Hash(key.Item5), Hash(key.Item6), Hash(key.Item7)), Hash(key.Item8));
    }
}
