using System.Collections.Concurrent;

namespace Vela.Runtime;

/// <summary>
/// Records executed statement locations for <c>vela test --coverage</c>. Generated code compiled with the
/// coverage option calls <see cref="Hit"/> once per statement execution; each location is stored once, so
/// the steady-state cost is one concurrent dictionary probe per statement and no allocation exists in
/// ordinary (non-coverage) builds because no calls are emitted at all.
/// </summary>
public static class VelaCoverage
{
    private static readonly ConcurrentDictionary<string, byte> Hits = new(StringComparer.Ordinal);

    /// <summary>Marks the statement at <paramref name="sourceLocation"/> as executed.</summary>
    /// <param name="sourceLocation">The <c>file:line:column</c> location emitted by the compiler.</param>
    public static void Hit(string sourceLocation)
    {
        ArgumentNullException.ThrowIfNull(sourceLocation);
        Hits.TryAdd(sourceLocation, 0);
    }

    /// <summary>Returns every executed statement location in ordinal order.</summary>
    /// <returns>The sorted locations recorded since the process started.</returns>
    public static string[] Snapshot()
    {
        var locations = Hits.Keys.ToArray();
        Array.Sort(locations, StringComparer.Ordinal);
        return locations;
    }
}
