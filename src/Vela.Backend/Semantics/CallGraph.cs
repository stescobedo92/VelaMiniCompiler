namespace Vela.Backend.Semantics;

/// <summary>What the bodies of a program can call. A body is known by a name, and an interface method leads to its implementations.</summary>
internal sealed class CallGraph
{
    /// <summary>Stands for every function that the program uses as a value, because nothing tells which one a value has.</summary>
    internal const string AnyValue = "()";

    private readonly Dictionary<string, HashSet<string>> _targets = new(StringComparer.Ordinal);
    private readonly HashSet<string> _calledInLoops = new(StringComparer.Ordinal);

    internal void Add(string caller, string target, bool isInLoop)
    {
        if (isInLoop)
        {
            _ = _calledInLoops.Add(target);
        }

        if (!_targets.TryGetValue(caller, out var targets))
        {
            _targets[caller] = targets = new HashSet<string>(StringComparer.Ordinal);
        }

        _ = targets.Add(target);
    }

    /// <summary>Returns the bodies that a loop runs, also through others.</summary>
    internal HashSet<string> FindRepeated()
    {
        var repeated = new HashSet<string>(_calledInLoops, StringComparer.Ordinal);
        var pending = new Stack<string>(repeated);
        while (pending.TryPop(out var name))
        {
            foreach (var target in _targets.GetValueOrDefault(name) ?? [])
            {
                if (repeated.Add(target))
                {
                    pending.Push(target);
                }
            }
        }

        return repeated;
    }

    /// <summary>
    /// Returns the bodies that may run again before they end. It discards the ones that call nothing else or that nothing else
    /// calls until there are none, so a body between two recursive ones is also returned. Time and memory are linear.
    /// </summary>
    internal HashSet<string> FindRecursive()
    {
        var remaining = new HashSet<string>(_targets.Keys, StringComparer.Ordinal);
        Discard(remaining, _targets);

        var callers = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var caller in remaining)
        {
            foreach (var target in _targets[caller])
            {
                if (!callers.TryGetValue(target, out var from))
                {
                    callers[target] = from = new HashSet<string>(StringComparer.Ordinal);
                }

                _ = from.Add(caller);
            }
        }

        Discard(remaining, callers);
        return remaining;
    }

    /// <summary>Removes the names without an edge to another one that remains, until every one has it.</summary>
    private static void Discard(HashSet<string> remaining, Dictionary<string, HashSet<string>> edges)
    {
        var sources = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        foreach (var name in remaining)
        {
            var count = 0;
            foreach (var target in edges.GetValueOrDefault(name) ?? [])
            {
                if (remaining.Contains(target))
                {
                    count++;
                    if (!sources.TryGetValue(target, out var from))
                    {
                        sources[target] = from = [];
                    }

                    from.Add(name);
                }
            }

            counts[name] = count;
            if (count == 0)
            {
                pending.Push(name);
            }
        }

        while (pending.TryPop(out var name))
        {
            _ = remaining.Remove(name);
            foreach (var source in sources.GetValueOrDefault(name) ?? [])
            {
                if (--counts[source] == 0)
                {
                    pending.Push(source);
                }
            }
        }
    }
}
