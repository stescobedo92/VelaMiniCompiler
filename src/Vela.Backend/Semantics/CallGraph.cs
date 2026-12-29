using System.Runtime.InteropServices;

namespace Vela.Backend.Semantics;

/// <summary>What the bodies of a program can call. A body is known by a name, and an interface method leads to its implementations.</summary>
internal sealed class CallGraph
{
    private readonly Dictionary<string, int> _numbers = new(StringComparer.Ordinal);
    private readonly List<string> _names = [];
    private readonly List<(int Caller, int Target, bool IsInLoop)> _calls = [];

    // The targets of a body are the ones from its start to the start of the next body. They are null after a change.
    private int[]? _starts;
    private int[] _targets = [];

    internal void Add(string caller, string target, bool isInLoop)
    {
        _calls.Add((NumberOf(caller), NumberOf(target), isInLoop));
        _starts = null;
    }

    /// <summary>Returns the bodies that a loop runs, also through others.</summary>
    internal HashSet<string> FindRepeated()
    {
        var repeated = new HashSet<string>(_calls.Where(static call => call.IsInLoop).Select(call => _names[call.Target]), StringComparer.Ordinal);
        AddTargets(repeated);
        return repeated;
    }

    /// <summary>Returns the bodies that may run again before they end. Time and memory are linear.</summary>
    /// <remarks>
    /// Tarjan's algorithm: it goes through the calls in depth, and every body knows the first one of its path that it can return
    /// to. The bodies between one that returns to itself and the end of the path call each other.
    /// </remarks>
    internal HashSet<string> FindRecursive()
    {
        var starts = IndexTargets();
        var recursive = new HashSet<string>(StringComparer.Ordinal);
        var order = new int[_names.Count];
        var first = new int[_names.Count];
        var isOpen = new bool[_names.Count];
        var open = new Stack<int>();
        var path = new Stack<(int Body, int Next)>();
        var count = 0;
        for (var root = 0; root < _names.Count; root++)
        {
            if (order[root] == 0)
            {
                path.Push((root, starts[root]));
            }

            while (path.TryPop(out var step))
            {
                var (body, next) = step;
                if (order[body] == 0)
                {
                    order[body] = first[body] = ++count;
                    isOpen[body] = true;
                    open.Push(body);
                }
                else
                {
                    // It comes back from the previous target.
                    CanReturnTo(body, _targets[next - 1]);
                }

                while (next < starts[body + 1] && order[_targets[next]] != 0)
                {
                    CanReturnTo(body, _targets[next++]);
                }

                if (next < starts[body + 1])
                {
                    path.Push((body, next + 1));
                    path.Push((_targets[next], starts[_targets[next]]));
                }
                else if (first[body] == order[body])
                {
                    Close(body);
                }
            }
        }

        return recursive;

        void CanReturnTo(int body, int target)
        {
            if (isOpen[target])
            {
                first[body] = Math.Min(first[body], first[target]);
            }
        }

        void Close(int body)
        {
            var isRecursive = open.Peek() != body || _targets.AsSpan(starts[body]..starts[body + 1]).Contains(body);
            int last;
            do
            {
                last = open.Pop();
                isOpen[last] = false;
                if (isRecursive)
                {
                    _ = recursive.Add(_names[last]);
                }
            }
            while (last != body);
        }
    }

    /// <summary>Adds what the bodies call, also through others.</summary>
    internal void AddTargets(HashSet<string> names)
    {
        var starts = IndexTargets();
        var pending = new Stack<string>(names);
        while (pending.TryPop(out var name))
        {
            if (!_numbers.TryGetValue(name, out var body))
            {
                continue;
            }

            foreach (var target in _targets.AsSpan(starts[body]..starts[body + 1]))
            {
                if (names.Add(_names[target]))
                {
                    pending.Push(_names[target]);
                }
            }
        }
    }

    private int NumberOf(string name)
    {
        ref var number = ref CollectionsMarshal.GetValueRefOrAddDefault(_numbers, name, out var exists);
        if (!exists)
        {
            number = _names.Count;
            _names.Add(name);
        }

        return number;
    }

    private int[] IndexTargets()
    {
        if (_starts is { } known)
        {
            return known;
        }

        var starts = new int[_names.Count + 1];
        foreach (var (caller, _, _) in _calls)
        {
            starts[caller]++;
        }

        for (var body = 1; body < starts.Length; body++)
        {
            starts[body] += starts[body - 1];
        }

        // Each start is now the end of the targets, and goes back as they are written.
        _targets = new int[_calls.Count];
        foreach (var (caller, target, _) in _calls)
        {
            _targets[--starts[caller]] = target;
        }

        return _starts = starts;
    }
}
