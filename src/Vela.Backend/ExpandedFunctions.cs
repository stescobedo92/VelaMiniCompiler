namespace Vela.Backend;

/// <summary>The functions that .NET can expand in others, with what each one adds to the method that has it.</summary>
internal sealed class ExpandedFunctions
{
    // .NET does not expand calls inside more than 20 others.
    private const int MaximumDepth = 20;

    // More than any method has room for.
    private const int MaximumSize = 10_000;

    private readonly Dictionary<string, MethodSummary> _functions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Size, LoopWork Work)> _known = new(StringComparer.Ordinal);

    public void Add(MethodSummary function) => _functions[function.Name] = function;

    /// <summary>Returns the size of a function and what it does, with all the ones that .NET can expand in it.</summary>
    public (int Size, LoopWork Work) Find(string name) => Find(name, 0);

    private (int Size, LoopWork Work) Find(string name, int depth)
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
        _known[name] = (function.Size, function.Work);
        long size = function.Size;
        var work = function.Work;
        foreach (var (target, count) in function.AlwaysExpanded.Select(static call => (call.Target, call.Count)).Concat(function.Sites.Select(static site => (site.Target, site.Count))))
        {
            var expanded = Find(target, depth + 1);
            size += (long)count * expanded.Size;
            work |= expanded.Work;
        }

        return _known[name] = ((int)Math.Min(size, MaximumSize), work);
    }
}
