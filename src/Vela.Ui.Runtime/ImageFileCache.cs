namespace Vela.Ui;

/// <summary>Per-screen LRU for encoded local images. Never caches remote, authenticated or data URLs.</summary>
internal sealed class ImageFileCache(int capacity = 32, int maxBytes = 8 * 1024 * 1024)
{
    private readonly Dictionary<string, LinkedListNode<Entry>> _files = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _order = [];
    private int _bytes;

    private sealed record Entry(string Path, DateTime LastWrite, byte[] Content);

    public async Task<byte[]> ReadAsync(string path)
    {
        var info = new FileInfo(path);
        var modified = info.LastWriteTimeUtc;
        var length = info.Length;
        lock (_files)
        {
            if (_files.TryGetValue(path, out var node) && node.Value.LastWrite == modified && node.Value.Content.Length == length)
            {
                _order.Remove(node);
                _order.AddFirst(node);
                return node.Value.Content;
            }
        }

        var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
        if (bytes.Length <= maxBytes && bytes.Length == length && File.GetLastWriteTimeUtc(path) == modified)
        {
            lock (_files)
            {
                if (_files.Remove(path, out var stale))
                {
                    _order.Remove(stale);
                    _bytes -= stale.Value.Content.Length;
                }

                _files.Add(path, _order.AddFirst(new Entry(path, modified, bytes)));
                _bytes += bytes.Length;
                while (_files.Count > capacity || _bytes > maxBytes)
                {
                    var last = _order.Last!.Value;
                    _order.RemoveLast();
                    _files.Remove(last.Path);
                    _bytes -= last.Content.Length;
                }
            }
        }

        return bytes;
    }
}
