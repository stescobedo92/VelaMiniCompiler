using Avalonia.Controls;
using Avalonia.Threading;

namespace Vela.Ui;

/// <summary>Tree-view and timer behavior for a Vela control handle.</summary>
public sealed partial class GuiControl
{
    private readonly List<TreeNodeState> _treeRoots = [];
    private readonly List<Action<string>> _treeHandlers = [];
    private readonly List<Action> _timerHandlers = [];
    private string _treeSelectedPath = string.Empty;
    private DispatcherTimer? _timer;
    private bool _timerRunning;
    private int _timerIntervalMilliseconds = 1000;

    internal void InitializeTree()
    {
        if (_control is not TreeView tree)
        {
            return;
        }

        tree.SelectionChanged += (_, _) =>
        {
            if (tree.SelectedItem is TreeViewItem item && FindTreeNode(item) is { } node)
            {
                SetTreeSelection(node, notify: true);
            }
        };
    }

    internal void TreeAdd(string path)
    {
        var segments = SplitTreePath(path);
        if (segments.Length == 0)
        {
            return;
        }

        TreeNodeState? parent = null;
        foreach (var segment in segments)
        {
            var siblings = parent?.Children ?? _treeRoots;
            var node = siblings.FirstOrDefault(candidate => string.Equals(candidate.Name, segment, StringComparison.Ordinal));
            if (node is null)
            {
                node = new TreeNodeState(segment, parent);
                if (_control is TreeView tree)
                {
                    node.Native = new TreeViewItem { Header = segment };
                    if (parent?.Native is { } parentItem)
                    {
                        parentItem.Items.Add(node.Native);
                    }
                    else
                    {
                        tree.Items.Add(node.Native);
                    }
                }

                siblings.Add(node);
            }

            parent = node;
        }
    }

    internal bool TreeRemove(string path)
    {
        var node = FindTreeNode(path);
        if (node is null)
        {
            return false;
        }

        var fullPath = TreePath(node);
        if (node.Native is not null)
        {
            if (node.Parent?.Native is { } parentItem)
            {
                parentItem.Items.Remove(node.Native);
            }
            else if (_control is TreeView tree)
            {
                tree.Items.Remove(node.Native);
            }
        }

        _ = (node.Parent?.Children ?? _treeRoots).Remove(node);
        if (_treeSelectedPath == fullPath || _treeSelectedPath.StartsWith(fullPath + "/", StringComparison.Ordinal))
        {
            _treeSelectedPath = string.Empty;
        }

        return true;
    }

    internal bool TreeExpand(string path)
    {
        var node = FindTreeNode(path);
        if (node is null)
        {
            return false;
        }

        for (var current = node; current is not null; current = current.Parent)
        {
            current.Expanded = true;
            if (current.Native is not null)
            {
                current.Native.IsExpanded = true;
            }
        }

        return true;
    }

    internal bool TreeSelect(string path)
    {
        var node = FindTreeNode(path);
        if (node is null)
        {
            return false;
        }

        _ = TreeExpand(path);
        if (_control is TreeView tree && node.Native is not null)
        {
            tree.SelectedItem = node.Native;
        }

        SetTreeSelection(node, notify: true);
        return true;
    }

    internal string TreeSelected() => _treeSelectedPath;

    internal void TreeClear()
    {
        _treeRoots.Clear();
        _treeSelectedPath = string.Empty;
        if (_control is TreeView tree)
        {
            tree.Items.Clear();
        }
    }

    internal void OnTreeSelected(Action<string> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _treeHandlers.Add(handler);
    }

    internal void InitializeTimer(int intervalMilliseconds, bool createNativeTimer)
    {
        _timerIntervalMilliseconds = Math.Max(1, intervalMilliseconds);
        if (!createNativeTimer)
        {
            return;
        }

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_timerIntervalMilliseconds) };
        _timer.Tick += (_, _) => FireTimerHandlers();
    }

    internal void OnTimerTick(Action handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _timerHandlers.Add(handler);
    }

    internal void StartTimer()
    {
        _timerRunning = true;
        _timer?.Start();
    }

    internal void StopTimer()
    {
        _timerRunning = false;
        _timer?.Stop();
    }

    internal bool IsTimerRunning => _timer?.IsEnabled ?? _timerRunning;

    internal void SetTimerInterval(int intervalMilliseconds)
    {
        _timerIntervalMilliseconds = Math.Max(1, intervalMilliseconds);
        if (_timer is not null)
        {
            _timer.Interval = TimeSpan.FromMilliseconds(_timerIntervalMilliseconds);
        }
    }

    /// <summary>Fires timer handlers once for tests and headless scripting.</summary>
    public void ScriptTimerTick() => FireTimerHandlers();

    internal void StopTimerDeep()
    {
        StopTimer();
        foreach (var child in _children.ToArray())
        {
            child.StopTimerDeep();
        }
    }

    private void FireTimerHandlers()
    {
        foreach (var handler in _timerHandlers.ToArray())
        {
            handler();
        }
    }

    private void SetTreeSelection(TreeNodeState node, bool notify)
    {
        var path = TreePath(node);
        var changed = !string.Equals(_treeSelectedPath, path, StringComparison.Ordinal);
        _treeSelectedPath = path;
        if (notify && changed)
        {
            foreach (var handler in _treeHandlers.ToArray())
            {
                handler(path);
            }
        }
    }

    private TreeNodeState? FindTreeNode(string path)
    {
        var segments = SplitTreePath(path);
        TreeNodeState? current = null;
        var siblings = _treeRoots;
        foreach (var segment in segments)
        {
            current = siblings.FirstOrDefault(candidate => string.Equals(candidate.Name, segment, StringComparison.Ordinal));
            if (current is null)
            {
                return null;
            }

            siblings = current.Children;
        }

        return current;
    }

    private TreeNodeState? FindTreeNode(TreeViewItem item)
    {
        foreach (var root in _treeRoots)
        {
            if (FindTreeNode(root, item) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static TreeNodeState? FindTreeNode(TreeNodeState node, TreeViewItem item)
    {
        if (ReferenceEquals(node.Native, item))
        {
            return node;
        }

        foreach (var child in node.Children)
        {
            if (FindTreeNode(child, item) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static string[] SplitTreePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static string TreePath(TreeNodeState node)
    {
        var segments = new List<string>();
        for (var current = node; current is not null; current = current.Parent)
        {
            segments.Add(current.Name);
        }

        segments.Reverse();
        return string.Join("/", segments);
    }

    private sealed class TreeNodeState(string name, TreeNodeState? parent)
    {
        public string Name { get; } = name;

        public TreeNodeState? Parent { get; } = parent;

        public List<TreeNodeState> Children { get; } = [];

        public TreeViewItem? Native { get; set; }

        public bool Expanded { get; set; }
    }
}
