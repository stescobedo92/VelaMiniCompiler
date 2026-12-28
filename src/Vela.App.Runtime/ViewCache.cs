namespace Vela.App;

/// <summary>The cache belongs to a single application. Only sites used by the last render survive.</summary>
internal sealed class ViewCache
{
    private const int Limit = 256;
    private readonly Dictionary<(string Site, string Key), (int Version, View Tree)> _entries = [];
    private readonly HashSet<(string Site, string Key)> _used = [];

    public View Get((string Site, string Key) key, int version, Func<View> create)
    {
        if (_entries.TryGetValue(key, out var value) && value.Version == version)
        {
            _used.Add(key);
            return value.Tree.Snapshot(true);
        }

        var view = create();
        if (_entries.Count < Limit || _entries.ContainsKey(key))
        {
            _used.Add(key);
            _entries[key] = (version, view);
            return view.Snapshot(true);
        }

        return view;
    }

    public void EndRender()
    {
        if (_used.Count != _entries.Count)
        {
            foreach (var key in _entries.Keys)
            {
                if (!_used.Contains(key))
                {
                    _entries.Remove(key);
                }
            }
        }

        _used.Clear();
    }
}
