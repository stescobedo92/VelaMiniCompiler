using System.Numerics;

namespace Vela.Runtime;

internal static class Dimensions
{
    public static int Index(int index, int length, string location) =>
        (uint)index < (uint)length ? index : throw new VelaIndexOutOfRangeException(index, length, location);

    public static int Area(int rows, int columns, string location) =>
        Contract.Capacity((long)Contract.Capacity(rows, 0, location) * Contract.Capacity(columns, 0, location), 0, location);
}

/// <summary>Contiguous matrix with checked row-major indexing.</summary>
public sealed class VelaMatrix<T>(int rows, int columns, string location)
{
    internal readonly VelaArray<T> Data = new(Dimensions.Area(rows, columns, location));

    /// <summary>Number of rows.</summary>
    public int Rows { get; } = rows;

    /// <summary>Number of columns.</summary>
    public int Columns { get; } = columns;

    /// <summary>Number of cells.</summary>
    public int Count => Data.Length;

    /// <summary>Reads the given cell.</summary>
    public T Get(int row, int column, string site) => Data.Get(Index(row, column, site), site);

    /// <summary>Updates the given cell.</summary>
    public void Set(int row, int column, T value, string site) => Data.Set(Index(row, column, site), value, site);

    private int Index(int row, int column, string site) =>
        Dimensions.Index(row, Rows, site) * Columns + Dimensions.Index(column, Columns, site);
}

/// <summary>Double matrix operations. Workers own disjoint rows and accumulate each cell in increasing k order.</summary>
public static class VelaMatrixOperations
{
    /// <summary>Computes the matrix product using row tiles and contiguous SIMD column blocks.</summary>
    public static VelaMatrix<double> Multiply(this VelaMatrix<double> left, VelaMatrix<double> right, string location)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (left.Columns != right.Rows)
        {
            throw new VelaFormatException("Incompatible matrix dimensions.", location);
        }

        var result = new VelaMatrix<double>(left.Rows, right.Columns, location);
        if (result.Count == 0 || left.Columns == 0)
        {
            return result;
        }

        var a = left.Data.Storage;
        var b = right.Data.Storage;
        var c = result.Data.Storage;
        const int tile = 16;
        var width = right.Columns;
        var depth = left.Columns;
        var tiles = 1 + (left.Rows - 1) / tile;
        if (tiles > 1 && (long)result.Count * depth >= 4_194_304 && Environment.ProcessorCount > 1)
        {
            Parallel.For(0, tiles, Product);
        }
        else
        {
            for (var t = 0; t < tiles; t++)
            {
                Product(t);
            }
        }

        foreach (var value in c)
        {
            if (!double.IsFinite(value))
            {
                throw new VelaOverflowException("matrix product", location);
            }
        }

        return result;

        void Product(int block)
        {
            var first = block * tile;
            var last = first + Math.Min(tile, left.Rows - first);
            for (var start = 0; start < width;)
            {
                var end = start + Math.Min(128, width - start);
                for (var i = first; i < last; i++)
                {
                    var row = i * width;
                    for (var k = 0; k < depth; k++)
                    {
                        var factor = a[i * depth + k];
                        var broadcast = new Vector<double>(factor);
                        var j = start;
                        for (; j <= end - Vector<double>.Count; j += Vector<double>.Count)
                        {
                            var sum = new Vector<double>(c, row + j) + broadcast * new Vector<double>(b, k * width + j);
                            sum.CopyTo(c, row + j);
                        }

                        for (; j < end; j++)
                        {
                            c[row + j] += factor * b[k * width + j];
                        }
                    }
                }

                start = end;
            }
        }
    }
}

/// <summary>Dense row-major tensor. The shape is copied once; coordinates are borrowed per access.</summary>
public sealed class VelaTensor<T>
{
    private readonly int[] _shape;
    private readonly VelaArray<T> _data;

    /// <summary>Creates a tensor with one or more dimensions.</summary>
    public VelaTensor(VelaVector<int> shape, string location)
    {
        ArgumentNullException.ThrowIfNull(shape);
        if (shape.Count == 0)
        {
            throw new VelaFormatException("A tensor needs at least one dimension.", location);
        }

        _shape = shape.Items.ToArray();
        var length = 1;
        foreach (var size in _shape)
        {
            length = Dimensions.Area(length, size, location);
        }

        _data = new VelaArray<T>(length);
    }

    /// <summary>Total number of cells.</summary>
    public int Count => _data.Length;

    /// <summary>Reads the element at the given coordinates.</summary>
    public T Get(VelaVector<int> coordinates, string site) => _data.Get(Index(coordinates, site), site);

    /// <summary>Writes the element at the given coordinates.</summary>
    public void Set(VelaVector<int> coordinates, T value, string site) => _data.Set(Index(coordinates, site), value, site);

    private int Index(VelaVector<int> coordinates, string site)
    {
        var items = coordinates.Items;
        if (items.Length != _shape.Length)
        {
            throw new VelaFormatException("Wrong number of tensor coordinates.", site);
        }

        var index = 0;
        for (var i = 0; i < items.Length; i++)
        {
            index = index * _shape[i] + Dimensions.Index(items[i], _shape[i], site);
        }

        return index;
    }
}

/// <summary>Fixed-height table of named, homogeneous columns. Each column uses contiguous storage.</summary>
public sealed class VelaColumnarTable<T>(int rows, string location)
{
    private readonly Dictionary<string, VelaArray<T>> _columns = new(StringComparer.Ordinal);

    /// <summary>Number of rows in every column.</summary>
    public int Count { get; } = Contract.Capacity(rows, 0, location);

    /// <summary>Attaches or replaces a column without copying it.</summary>
    public void Put(string name, VelaArray<T> column, string site)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (column.Length != Count)
        {
            throw new VelaFormatException("Column length differs from the number of rows.", site);
        }

        _columns[name] = column;
    }

    /// <summary>Returns the live array for a named column.</summary>
    public VelaArray<T> Column(string name, string site) =>
        _columns.TryGetValue(name, out var column) ? column : throw new VelaKeyNotFoundException(name, site);
}
