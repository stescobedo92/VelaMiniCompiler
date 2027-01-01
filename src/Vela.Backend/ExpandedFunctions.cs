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

    /// <summary>
    /// Returns the depth of the deepest calls that stay as they are, because their expansion would make a loop slower. A loop
    /// without expansions always matters more than the ones around it.
    /// </summary>
    /// <param name="loops">The code of a method that is outside its loops, and then the loops in the order of the code.</param>
    public int DepthToKeep(IEnumerable<LoopSummary> loops)
    {
        var depth = -1;
        var hasExpansions = false;
        foreach (var loop in loops)
        {
            var work = loop.AlwaysExpanded.Aggregate(loop.Work, (work, call) => work | Find(call.Target).Work);
            var expands = loop.Sites.Any(site => !Find(site.Target).Work.HasFlag(LoopWork.Chooses));
            hasExpansions |= expands && loop.Depth > 0;

            // A loop that fills a collection for the ones after it can take longer, because .NET gives its registers to the expansions. They usually save more.
            var losesWork = work.HasFlag(LoopWork.UsesQueues)
                || (!expands && (work.HasFlag(LoopWork.ReadsElements) || (hasExpansions && work.HasFlag(LoopWork.UsesCollections))));
            depth = Math.Max(depth, losesWork ? loop.Depth : expands ? -1 : loop.Depth - 1);
        }

        return depth;
    }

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
        long size = function.Size;
        var work = function.Loops.Aggregate(LoopWork.None, static (work, loop) => work | loop.Work);
        _known[name] = (function.Size, work);

        // A copy calls the functions of its sites, but .NET can also expand a short one that does not ask for it.
        foreach (var (target, count) in function.Loops.SelectMany(static loop => loop.AlwaysExpanded.Concat(loop.Sites.Select(static site => (site.Target, site.Count)))))
        {
            var expanded = Find(target, depth + 1);
            size += (long)count * expanded.Size;
            work |= expanded.Work;
        }

        return _known[name] = ((int)Math.Min(size, MaximumSize), work);
    }
}
