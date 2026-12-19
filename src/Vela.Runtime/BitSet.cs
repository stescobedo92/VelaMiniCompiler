using System.Collections;
using System.Numerics;

namespace Vela.Runtime;

/// <summary>Provides packed bit storage with O(1) access to individual bits.</summary>
public sealed class BitSet : IEnumerable<int>
{
    private ulong[] _words;

    /// <summary>Initializes a bit set with the requested non-negative bit capacity.</summary>
    /// <param name="capacity">The number of addressable bits.</param>
    public BitSet(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _words = new ulong[WordCount(capacity)];
        Capacity = capacity;
    }

    /// <summary>Gets the number of addressable bits.</summary>
    public int Capacity { get; private set; }

    /// <summary>Sets the bit at <paramref name="index"/>.</summary>
    /// <param name="index">The zero-based bit index.</param>
    public void Set(int index)
    {
        ValidateIndex(index);
        _words[(uint)index >> 6] |= 1UL << index;
    }

    /// <summary>Sets the bit at <paramref name="index"/>, reporting a Vela bounds failure at <paramref name="sourceLocation"/>.</summary>
    /// <param name="index">The zero-based bit index.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    public void Set(int index, string sourceLocation)
    {
        VelaGuards.RequireIndex(index, Capacity, sourceLocation);
        _words[(uint)index >> 6] |= 1UL << index;
    }

    /// <summary>Clears the bit at <paramref name="index"/>.</summary>
    /// <param name="index">The zero-based bit index.</param>
    public void Clear(int index)
    {
        ValidateIndex(index);
        _words[(uint)index >> 6] &= ~(1UL << index);
    }

    /// <summary>Clears the bit at <paramref name="index"/>, reporting a Vela bounds failure at <paramref name="sourceLocation"/>.</summary>
    /// <param name="index">The zero-based bit index.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    public void Clear(int index, string sourceLocation)
    {
        VelaGuards.RequireIndex(index, Capacity, sourceLocation);
        _words[(uint)index >> 6] &= ~(1UL << index);
    }

    /// <summary>Determines whether the bit at <paramref name="index"/> is set.</summary>
    /// <param name="index">The zero-based bit index.</param>
    /// <returns><see langword="true"/> when the bit is set; otherwise, <see langword="false"/>.</returns>
    public bool Contains(int index)
    {
        ValidateIndex(index);
        return (_words[(uint)index >> 6] & (1UL << index)) != 0;
    }

    /// <summary>Determines whether the bit at <paramref name="index"/> is set, reporting a Vela bounds failure at <paramref name="sourceLocation"/>.</summary>
    /// <param name="index">The zero-based bit index.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns><see langword="true"/> when the bit is set; otherwise, <see langword="false"/>.</returns>
    public bool Contains(int index, string sourceLocation)
    {
        VelaGuards.RequireIndex(index, Capacity, sourceLocation);
        return (_words[(uint)index >> 6] & (1UL << index)) != 0;
    }

    /// <summary>Ensures that the bit set can address at least <paramref name="capacity"/> bits.</summary>
    /// <param name="capacity">The requested minimum bit capacity.</param>
    public void Reserve(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        if (capacity <= Capacity)
        {
            return;
        }

        Array.Resize(ref _words, WordCount(capacity));
        Capacity = capacity;
    }

    /// <summary>Clears every bit while retaining the allocated capacity.</summary>
    public void Clear() => Array.Clear(_words);

    /// <summary>Returns an enumerator over the indexes of the set bits in ascending order.</summary>
    /// <returns>A value-type enumerator over the set bit indexes.</returns>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<int> IEnumerable<int>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Enumerates set bit indexes in ascending order, skipping clear words in O(1) each.</summary>
    public struct Enumerator : IEnumerator<int>
    {
        private readonly BitSet _owner;
        private int _wordIndex;
        private ulong _word;

        internal Enumerator(BitSet owner)
        {
            _owner = owner;
            _wordIndex = -1;
            _word = 0;
            Current = -1;
        }

        /// <summary>Gets the current set bit index.</summary>
        public int Current { get; private set; }

        object IEnumerator.Current => Current;

        /// <summary>Advances to the next set bit.</summary>
        /// <returns><see langword="true"/> while set bits remain.</returns>
        public bool MoveNext()
        {
            while (_word == 0)
            {
                _wordIndex++;
                if (_wordIndex >= _owner._words.Length)
                {
                    Current = -1;
                    return false;
                }

                _word = _owner._words[_wordIndex];
            }

            var bit = BitOperations.TrailingZeroCount(_word);
            _word &= _word - 1;
            Current = (_wordIndex << 6) + bit;
            return Current < _owner.Capacity;
        }

        void IEnumerator.Reset() => throw new NotSupportedException();

        /// <summary>Releases the enumerator; it owns no resources.</summary>
        public void Dispose()
        {
        }
    }

    private static int WordCount(int capacity) => checked((capacity + 63) / 64);

    private void ValidateIndex(int index)
    {
        if ((uint)index >= (uint)Capacity)
        {
            throw new ArgumentOutOfRangeException(nameof(index), "Bit index is outside the configured capacity.");
        }
    }
}
