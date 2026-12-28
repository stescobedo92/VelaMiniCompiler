namespace Vela.Runtime.Tests;

public sealed class StorageBoundaryTests
{
    private const string Site = "storage.vela:12:9";

    [Theory]
    [InlineData(17, 5, 131)]
    [InlineData(129, 256, 129)]
    public void MatrixProductsIncludeTheLastRowTileAndTheScalarRemainder(int rows, int depth, int columns)
    {
        var left = new VelaMatrix<double>(rows, depth, Site);
        var right = new VelaMatrix<double>(depth, columns, Site);
        for (var k = 0; k < depth; k++)
        {
            for (var i = 0; i < rows; i++)
            {
                left.Set(i, k, i - k, Site);
            }

            for (var j = 0; j < columns; j++)
            {
                right.Set(k, j, j + k, Site);
            }
        }

        var result = left.Multiply(right, Site);
        Assert.Equal(rows * columns, result.Count);
        for (var i = 0; i < rows; i++)
        {
            for (var j = 0; j < columns; j++)
            {
                double expected = 0;
                for (var k = 0; k < depth; k++)
                {
                    expected += (i - k) * (j + k);
                }

                Assert.Equal(expected, result.Get(i, j, Site));
            }
        }
    }

    [Fact]
    public void EmptyProductsAndInvalidDimensionsDoNotReadStorage()
    {
        var empty = new VelaMatrix<double>(3, 0, Site);
        var product = empty.Multiply(new VelaMatrix<double>(0, 5, Site), Site);
        Assert.Equal(0d, product.Get(2, 4, Site));
        Assert.Throws<VelaFormatException>(() => empty.Multiply(empty, Site));
        Assert.Throws<VelaFormatException>(() => new VelaMatrix<int>(65_536, 65_536, Site));
        var matrix = new VelaMatrix<double>(1, 1, Site);
        matrix.Set(0, 0, double.MaxValue, Site);
        Assert.Equal(Site, Assert.Throws<VelaOverflowException>(() => matrix.Multiply(matrix, Site)).SourceLocation);
    }

    [Fact]
    public void TensorShapeIsCopiedAndAnIndexCannotSpillIntoTheNextRow()
    {
        var shape = new VelaVector<int>([2, 3]);
        var tensor = new VelaTensor<int>(shape, Site);
        shape.Clear();
        tensor.Set(new VelaVector<int>([1, 0]), 12, Site);
        Assert.Throws<VelaFormatException>(() => tensor.Get(shape, Site));
        Assert.Throws<VelaIndexOutOfRangeException>(() => tensor.Set(new VelaVector<int>([0, 3]), 99, Site));
        Assert.Equal(12, tensor.Get(new VelaVector<int>([1, 0]), Site));
        Assert.Throws<VelaFormatException>(() => new VelaTensor<int>(new VelaVector<int>([0, -1]), Site));
    }

    [Fact]
    public void WindowsAndColumnsShareOnlyValidCells()
    {
        var data = new VelaArray<int>(4);
        var table = new VelaColumnarTable<int>(4, Site);
        table.Put("a", data, Site);
        var slice = new VelaSlice<int>(table.Column("a", Site), 1, 2, Site);
        slice.Set(1, 5, Site);
        Assert.Throws<VelaIndexOutOfRangeException>(() => slice.Set(2, 99, Site));
        Assert.Throws<VelaFormatException>(() => new VelaSlice<int>(data, 2, int.MaxValue, Site));
        Assert.Throws<VelaFormatException>(() => table.Put("a", new VelaArray<int>(3), Site));
        Assert.Equal(5, table.Column("a", Site)[2]);
        Assert.Equal(0, data[3]);
        Assert.Throws<VelaKeyNotFoundException>(() => table.Column("A", Site));
    }

    [Fact]
    public void CompressedGraphCopiesRowsAndChecksBothVertexAndEdge()
    {
        var row = new VelaVector<int>([1, 1, 0]);
        var rows = new VelaVector<VelaVector<int>>([row, new()]);
        var graph = new VelaCsrGraph(rows, Site);
        row.Clear();
        Assert.Equal(3, graph.Degree(0, Site));
        Assert.Equal(0, graph.Neighbor(0, 2, Site));
        Assert.Throws<VelaIndexOutOfRangeException>(() => graph.Neighbor(1, 0, Site));
        Assert.Throws<VelaIndexOutOfRangeException>(() => graph.Degree(-1, Site));
        row.Append(2);
        Assert.Throws<VelaIndexOutOfRangeException>(() => new VelaCsrGraph(rows, Site));
    }
}
