using Vela.Runtime;

namespace Vela.App;

/// <summary>A view that is on the screen, with the state that only the host changes.</summary>
internal sealed class MountedView(int id, View view)
{
    public int Id { get; } = id;

    public View View { get; set; } = view;

    public List<MountedView>? Children { get; set; }

    /// <summary>The text that the input shows now. It differs from the view after the user types.</summary>
    public string Value { get; set; } = view.Value;

    /// <summary>The option or the mark that the control shows now.</summary>
    public int Number { get; set; } = view.Number;

    /// <summary>A copy, because the program can change its own list after it describes the screen.</summary>
    public string[] Options { get; set; } = view.Options is { } options ? [.. options] : [];

    /// <summary>Marks the views that the new description still contains.</summary>
    public bool IsKept { get; set; }
}

/// <summary>Compares each new description of the screen with the previous one, and writes only the differences.</summary>
internal sealed class ViewTree
{
    /// <summary>How far to look for a view without a name after others that disappeared.</summary>
    private const int Lookahead = 8;

    private readonly Dictionary<int, MountedView> _views = [];
    private readonly Stack<List<MountedView>> _lists = new();
    private readonly PatchWriter _patch = new();
    private MountedView? _root;
    private int _lastId;

    // A control can have changed on the host even if the program chose the same view again.
    internal bool InputChanged { get; set; }

    /// <summary>The changes since the last call of <see cref="Update"/> or <see cref="Mount"/>.</summary>
    public Span<byte> Patch => _patch.Written;

    public MountedView? Root => _root;

    public MountedView? Find(int id) => _views.GetValueOrDefault(id);

    /// <summary>Writes the changes from the current screen to <paramref name="next"/>.</summary>
    public void Update(View next)
    {
        _patch.Clear();
        if (_root is { } root && IsSame(root.View, next))
        {
            Change(root, next);
            InputChanged = false;
            return;
        }

        if (_root is { } old)
        {
            Remove(old);
        }

        _root = Create(next);
        InputChanged = false;
        _patch.Write(PatchOperation.Insert, 0, _root.Id);
        _patch.Write(0);
    }

    /// <summary>Writes the whole screen again, for a host that lost it.</summary>
    public void Mount()
    {
        _patch.Clear();
        if (_root is { } root)
        {
            Describe(root);
            _patch.Write(PatchOperation.Insert, 0, root.Id);
            _patch.Write(0);
        }
    }

    private static bool IsSame(View old, View next) =>
        old.Kind == next.Kind && string.Equals(old.Name, next.Name, StringComparison.Ordinal);

    private MountedView Create(View view)
    {
        var mounted = new MountedView(checked(++_lastId), view);
        _views.Add(mounted.Id, mounted);
        if (view.Children is { } children)
        {
            mounted.Children = new List<MountedView>(children.Count);
            Properties(mounted);
            for (var index = 0; index < children.Count; index++)
            {
                var child = Create(children[index]);
                mounted.Children.Add(child);
                Insert(mounted, child, index);
            }
        }
        else
        {
            Properties(mounted);
        }

        return mounted;
    }

    private void Describe(MountedView mounted)
    {
        Properties(mounted);
        for (var index = 0; index < mounted.Children?.Count; index++)
        {
            Describe(mounted.Children[index]);
            Insert(mounted, mounted.Children[index], index);
        }
    }

    private void Properties(MountedView mounted)
    {
        var view = mounted.View;
        _patch.Write(PatchOperation.Create, mounted.Id, view.Kind);
        if (view.Text.Length > 0)
        {
            _patch.Write(PatchOperation.Text, mounted.Id, view.Text);
        }

        if (mounted.Options.Length > 0)
        {
            Options(mounted);
        }

        if (mounted.Value.Length > 0)
        {
            _patch.Write(PatchOperation.Value, mounted.Id, mounted.Value);
        }

        // A host selects nothing when it receives the options.
        if (mounted.Number != (mounted.Options.Length > 0 ? -1 : 0))
        {
            _patch.Write(PatchOperation.Number, mounted.Id, mounted.Number);
        }

        if (view.Style != ViewStyle.None)
        {
            _patch.Write(PatchOperation.Style, mounted.Id, (int)view.Style);
        }
    }

    private void Options(MountedView mounted)
    {
        _patch.Write(PatchOperation.Options, mounted.Id, mounted.Options.Length);
        foreach (var option in mounted.Options)
        {
            _patch.Write(option);
        }
    }

    private void Insert(MountedView parent, MountedView child, int index)
    {
        _patch.Write(PatchOperation.Insert, parent.Id, child.Id);
        _patch.Write(index);
    }

    private void Change(MountedView mounted, View next)
    {
        var old = mounted.View;
        mounted.View = next;
        if (old.Text != next.Text)
        {
            _patch.Write(PatchOperation.Text, mounted.Id, next.Text);
        }

        if (next.Options is { } options && !HasSameOptions(mounted.Options, options))
        {
            // A host selects nothing in a new list of options.
            mounted.Options = [.. options];
            Options(mounted);
            mounted.Number = -1;
        }

        if (mounted.Value != next.Value)
        {
            mounted.Value = next.Value;
            _patch.Write(PatchOperation.Value, mounted.Id, next.Value);
        }

        if (mounted.Number != next.Number)
        {
            mounted.Number = next.Number;
            _patch.Write(PatchOperation.Number, mounted.Id, next.Number);
        }

        if (old.Style != next.Style)
        {
            _patch.Write(PatchOperation.Style, mounted.Id, (int)next.Style);
        }

        if (next.Children is { } children && (InputChanged || !next.IsMemoized || !old.IsMemoized ||
            !ReferenceEquals(old.Children, children)))
        {
            Children(mounted, children);
        }
    }

    private static bool HasSameOptions(string[] old, VelaVector<string> next)
    {
        if (old.Length != next.Count)
        {
            return false;
        }

        for (var index = 0; index < old.Length; index++)
        {
            if (old[index] != next[index])
            {
                return false;
            }
        }

        return true;
    }

    private void Children(MountedView parent, VelaVector<View> next)
    {
        var current = parent.Children!;
        var result = _lists.TryPop(out var reused) ? reused : [];
        Match(current, next, result);

        for (var index = current.Count - 1; index >= 0; index--)
        {
            if (current[index].IsKept)
            {
                current[index].IsKept = false;
            }
            else
            {
                Remove(current[index]);
                current.RemoveAt(index);
            }
        }

        // `current` now follows what the host shows, one change at a time, until it equals `result`.
        for (var index = 0; index < result.Count; index++)
        {
            var wanted = result[index];
            if (index < current.Count && current[index] == wanted)
            {
                continue;
            }

            var position = index < current.Count ? current.IndexOf(wanted, index) : -1;
            if (position == index + 1)
            {
                // One view moved down. Taking it out once is cheaper than moving all the others up.
                _patch.Write(PatchOperation.Detach, current[index].Id);
                current.RemoveAt(index);
                continue;
            }

            if (position >= 0)
            {
                _patch.Write(PatchOperation.Detach, wanted.Id);
                current.RemoveAt(position);
            }

            current.Insert(index, wanted);
            Insert(parent, wanted, index);
        }

        parent.Children = result;
        current.Clear();
        _lists.Push(current);
    }

    /// <summary>Finds the mounted view of each new view, and changes or creates it.</summary>
    private void Match(List<MountedView> current, VelaVector<View> next, List<MountedView> result)
    {
        Dictionary<string, MountedView>? names = null;
        var cursor = 0;
        for (var index = 0; index < next.Count; index++)
        {
            var view = next[index];
            MountedView? found = null;
            if (view.Name is { } name)
            {
                if (index < current.Count && !current[index].IsKept && IsSame(current[index].View, view))
                {
                    found = current[index];
                }
                else
                {
                    names ??= Names(current);
                    found = names.TryGetValue(name, out var named) && !named.IsKept && named.View.Kind == view.Kind ? named : null;
                }
            }
            else
            {
                for (var candidate = cursor; candidate < current.Count && candidate < cursor + Lookahead; candidate++)
                {
                    if (!current[candidate].IsKept && IsSame(current[candidate].View, view))
                    {
                        found = current[candidate];
                        cursor = candidate + 1;
                        break;
                    }
                }
            }

            if (found is null)
            {
                found = Create(view);
            }
            else
            {
                found.IsKept = true;
                Change(found, view);
            }

            result.Add(found);
        }
    }

    private static Dictionary<string, MountedView> Names(List<MountedView> views)
    {
        var names = new Dictionary<string, MountedView>(views.Count, StringComparer.Ordinal);
        foreach (var view in views)
        {
            if (view.View.Name is { } name)
            {
                names.TryAdd(name, view);
            }
        }

        return names;
    }

    private void Remove(MountedView mounted)
    {
        _patch.Write(PatchOperation.Remove, mounted.Id);
        Forget(mounted);
    }

    private void Forget(MountedView mounted)
    {
        _views.Remove(mounted.Id);
        if (mounted.Children is { } children)
        {
            foreach (var child in children)
            {
                Forget(child);
            }
        }
    }
}
