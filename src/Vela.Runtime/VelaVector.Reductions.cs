namespace Vela.Runtime;

public sealed partial class VelaVector<T>
{
    /// <summary>Maps directly into a wide accumulator. Only the final conversion can overflow.</summary>
    public int MapSum<TFunction>(TFunction convert, string mapLocation, string sumLocation)
        where TFunction : struct, IVelaFunction<T, int>
    {
        long total = 0;
        var version = _version;
        foreach (var item in Items)
        {
            total += convert.Invoke(item);
            RequireUnchanged(version, "map", mapLocation);
        }

        return FinishSum(total, sumLocation);
    }

    /// <summary>Maps with a delegate when the callback needs a closure.</summary>
    public int MapSum(Func<T, int> convert, string mapLocation, string sumLocation) =>
        MapSum(new VelaFunction<T, int>(convert), mapLocation, sumLocation);

    /// <summary>Filters integers into a sum without allocating a list of accepted items.</summary>
    public int FilterSum<TFunction>(TFunction accept, string filterLocation, string sumLocation)
        where TFunction : struct, IVelaFunction<T, bool>
    {
        if (typeof(T) != typeof(int))
        {
            throw new InvalidOperationException("FilterSum requires a list of Int.");
        }

        long total = 0;
        var version = _version;
        foreach (var item in Items)
        {
            var keep = accept.Invoke(item);
            RequireUnchanged(version, "filter", filterLocation);
            total += keep ? (int)(object)item! : 0;
        }

        return FinishSum(total, sumLocation);
    }

    /// <summary>Filters integers with a delegate.</summary>
    public int FilterSum(Func<T, bool> accept, string filterLocation, string sumLocation) =>
        FilterSum(new VelaFunction<T, bool>(accept), filterLocation, sumLocation);

    private static int FinishSum(long total, string location) =>
        total is >= int.MinValue and <= int.MaxValue ? (int)total : throw new VelaOverflowException("sum", location);
}
