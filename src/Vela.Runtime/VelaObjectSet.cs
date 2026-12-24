using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>Finds which objects of a small collection are the same one. It keeps their positions in the memory that it receives.</summary>
internal readonly ref struct VelaObjectSet
{
    // Zero is an empty place, so each position is one more.
    private readonly Span<int> _places;

    public VelaObjectSet(int count, Span<int> places)
    {
        _places = places[..SizeFor(count)];
        _places.Clear();
    }

    /// <summary>Returns how many places a set needs, which leaves half of them empty.</summary>
    public static int SizeFor(int count) => (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(count, 1) * 2);

    /// <summary>Adds the object at a position, and returns the position of the same object if the set has it, or -1.</summary>
    public int Add<T>(ReadOnlySpan<T> objects, int index)
        where T : class
    {
        if (objects[index] is not { } item)
        {
            return -1;
        }

        var place = Search(objects, item);
        if (_places[place] > 0)
        {
            return _places[place] - 1;
        }

        _places[place] = index + 1;
        return -1;
    }

    /// <summary>Returns the position of an object, or -1.</summary>
    public int Find<T>(ReadOnlySpan<T> objects, T item)
        where T : class => _places[Search(objects, item)] - 1;

    private int Search<T>(ReadOnlySpan<T> objects, T item)
        where T : class
    {
        var place = RuntimeHelpers.GetHashCode(item) & (_places.Length - 1);
        while (_places[place] > 0 && !ReferenceEquals(objects[_places[place] - 1], item))
        {
            place = (place + 1) & (_places.Length - 1);
        }

        return place;
    }
}
