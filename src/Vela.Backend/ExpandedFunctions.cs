namespace Vela.Backend;

/// <summary>The functions that .NET can expand in others, with what each one adds to the method that has it.</summary>
internal sealed class ExpandedFunctions
{
    // .NET does not expand calls inside more than 20 others.
    private const int MaximumDepth = 20;

    // More than any method has room for.
    private const int MaximumSize = 10_000;

    private readonly Dictionary<string, MethodSummary> _functions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Size, bool ReadsElements)> _known = new(StringComparer.Ordinal);

    public void Add(MethodSummary function) => _functions[function.Name] = function;

    /// <summary>Returns the size of a function, and whether it reads elements, with all the ones that .NET can expand in it.</summary>
    public (int Size, bool ReadsElements) Find(string name) => Find(name, 0);

    private (int Size, bool ReadsElements) Find(string name, int depth)
    {
        if (_known.TryGetValue(name, out var known))
        {
            return known;
        }

        if (depth > MaximumDepth || !_functions.TryGetValue(name, out var function))
        {
            return default;
        }

        // A function that calls itself is only one of its own expansions.
        _known[name] = (function.Size, function.ReadsElements);
        long size = function.Size;
        var readsElements = function.ReadsElements;
        foreach (var (target, count) in function.AlwaysExpanded.Select(static call => (call.Target, call.Count)).Concat(function.Sites.Select(static site => (site.Target, site.Count))))
        {
            var expanded = Find(target, depth + 1);
            size += (long)count * expanded.Size;
            readsElements |= expanded.ReadsElements;
        }

        return _known[name] = ((int)Math.Min(size, MaximumSize), readsElements);
    }
}
