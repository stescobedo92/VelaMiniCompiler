using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Vela.Ui;

/// <summary>Advanced layout and utility state for a Vela form.</summary>
public sealed partial class GuiForm
{
    private readonly List<GuiControl> _rootControls = [];
    private string _headlessClipboard = string.Empty;

    internal string HeadlessClipboard
    {
        get => _headlessClipboard;
        set => _headlessClipboard = value;
    }

    internal void RegisterRootControl(GuiControl control)
    {
        if (!_rootControls.Contains(control))
        {
            _rootControls.Add(control);
        }

        control.SetNativeParentPanel(_root);
    }

    internal void UnregisterRootControl(GuiControl control) => _rootControls.Remove(control);

    internal void StopAllTimers()
    {
        foreach (var control in _rootControls.ToArray())
        {
            control.StopTimerDeep();
        }
    }
}

/// <summary>Container, tab, and styling behavior for a Vela control handle.</summary>
public sealed partial class GuiControl
{
    private readonly List<GuiControl> _children = [];
    private readonly List<(string Title, GuiControl Child)> _tabEntries = [];
    private readonly List<Action<int>> _tabHandlers = [];
    private GuiControl? _logicalParent;
    private GuiControl? _tabOwner;
    private Panel? _containerPanel;
    private Panel? _nativeParentPanel;
    private TabItem? _tabItem;
    private string _dock = "fill";
    private int _selectedTabIndex = -1;
    private (int X, int Y, int Width, int Height)? _bounds;

    internal GuiForm Form => _form;

    internal Control? NativeControl => _control;

    internal GuiControl? LogicalParent => _logicalParent;

    internal IReadOnlyList<GuiControl> Children => _children;

    internal bool IsContainer => Kind is "panel" or "groupbox";

    internal Panel? ContainerPanel => _containerPanel ?? _control as Panel;

    internal void SetNativeParentPanel(Panel? panel) => _nativeParentPanel = panel;

    internal void SetContainerPanel(Panel? panel) => _containerPanel = panel;

    internal void SetDock(string dock)
    {
        _dock = dock.Trim().ToLowerInvariant() switch
        {
            "top" => "top",
            "bottom" => "bottom",
            "left" => "left",
            "right" => "right",
            _ => "fill",
        };
        ApplyDock();
    }

    internal void AttachTo(GuiControl parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (!ReferenceEquals(_form, parent._form))
        {
            throw new InvalidOperationException("A control can only be attached to a container in the same form.");
        }

        if (!parent.IsContainer)
        {
            throw new InvalidOperationException($"Control kind '{parent.Kind}' cannot contain child controls.");
        }

        for (var ancestor = parent; ancestor is not null; ancestor = ancestor._logicalParent ?? ancestor._tabOwner)
        {
            if (ReferenceEquals(ancestor, this))
            {
                throw new InvalidOperationException("A container cannot contain itself or one of its ancestors.");
            }
        }

        Detach();
        _logicalParent = parent;
        parent._children.Add(this);
        if (_control is not null && parent.ContainerPanel is { } panel)
        {
            panel.Children.Add(_control);
            _nativeParentPanel = panel;
            ApplyDock();
            ApplyCanvasBounds(panel);
        }
    }

    internal void AddTab(string title, GuiControl child)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(child);
        if (Kind != "tabs")
        {
            throw new InvalidOperationException("Tabs can only be added to a tabs control.");
        }

        if (!ReferenceEquals(_form, child._form))
        {
            throw new InvalidOperationException("A tab page must belong to the same form as its tabs control.");
        }

        child.Detach();
        child._tabOwner = this;
        _children.Add(child);
        _tabEntries.Add((title, child));
        if (_control is TabControl tabs)
        {
            var item = new TabItem { Header = title, Content = child._control };
            child._tabItem = item;
            tabs.Items.Add(item);
        }

        if (_selectedTabIndex < 0)
        {
            _selectedTabIndex = 0;
            if (_control is TabControl tabControl)
            {
                tabControl.SelectedIndex = 0;
            }
        }
    }

    internal int SelectedTabIndex => _control is TabControl tabs ? tabs.SelectedIndex : _selectedTabIndex;

    internal bool SelectTab(int index)
    {
        if (Kind != "tabs" || index < 0 || index >= _tabEntries.Count)
        {
            return false;
        }

        var changed = _selectedTabIndex != index;
        _selectedTabIndex = index;
        if (_control is TabControl tabs && tabs.SelectedIndex != index)
        {
            tabs.SelectedIndex = index;
        }

        if (changed)
        {
            foreach (var handler in _tabHandlers)
            {
                handler(index);
            }
        }

        return true;
    }

    internal void OnTabChanged(Action<int> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _tabHandlers.Add(handler);
    }

    internal void InitializeTabs()
    {
        if (_control is not TabControl tabs)
        {
            return;
        }

        tabs.SelectionChanged += (_, _) =>
        {
            var index = tabs.SelectedIndex;
            if (index == _selectedTabIndex)
            {
                return;
            }

            _selectedTabIndex = index;
            foreach (var handler in _tabHandlers)
            {
                handler(index);
            }
        };
    }

    internal void FocusControl() => _control?.Focus();

    internal void SetToolTip(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_control is not null)
        {
            ToolTip.SetTip(_control, text);
        }
    }

    internal void SetBounds(int x, int y, int width, int height)
    {
        _bounds = (x, y, width, height);
        if (_control is null)
        {
            return;
        }

        if (width > 0)
        {
            _control.Width = width;
        }

        if (height > 0)
        {
            _control.Height = height;
        }

        if (_nativeParentPanel is not null)
        {
            ApplyCanvasBounds(_nativeParentPanel);
        }
    }

    internal void SetMargin(int left, int top, int right, int bottom)
    {
        if (_control is not null)
        {
            _control.Margin = new Thickness(left, top, right, bottom);
        }
    }

    internal void SetFontSize(int size)
    {
        if (_control is not null)
        {
            TextElement.SetFontSize(_control, Math.Clamp(size, 6, 96));
        }
    }

    internal void SetForeground(string color)
    {
        ArgumentNullException.ThrowIfNull(color);
        if (_control is not null && Brush.Parse(color) is { } brush)
        {
            TextElement.SetForeground(_control, brush);
        }
    }

    internal void SetBackground(string color)
    {
        ArgumentNullException.ThrowIfNull(color);
        if (_control is null || Brush.Parse(color) is not { } brush)
        {
            return;
        }

        switch (_control)
        {
            case Panel panel:
                panel.Background = brush;
                break;
            case Border border:
                border.Background = brush;
                break;
            case ContentControl content:
                content.Background = brush;
                break;
            case TextBox textBox:
                textBox.Background = brush;
                break;
        }
    }

    private void Detach()
    {
        if (_tabOwner is not null)
        {
            var owner = _tabOwner;
            var index = owner._tabEntries.FindIndex(entry => ReferenceEquals(entry.Child, this));
            if (index >= 0)
            {
                owner._tabEntries.RemoveAt(index);
                owner._children.Remove(this);
                if (owner._control is TabControl tabs && _tabItem is not null)
                {
                    _tabItem.Content = null;
                    tabs.Items.Remove(_tabItem);
                }

                if (owner._selectedTabIndex >= owner._tabEntries.Count)
                {
                    owner._selectedTabIndex = owner._tabEntries.Count - 1;
                }
            }

            _tabOwner = null;
            _tabItem = null;
        }
        else if (_logicalParent is not null)
        {
            _logicalParent._children.Remove(this);
            _logicalParent = null;
        }
        else
        {
            _form.UnregisterRootControl(this);
        }

        if (_control is not null)
        {
            _nativeParentPanel?.Children.Remove(_control);
        }

        _nativeParentPanel = null;
    }

    private void ApplyDock()
    {
        if (_control is null || _nativeParentPanel is not DockPanel)
        {
            return;
        }

        DockPanel.SetDock(_control, _dock switch
        {
            "top" => Dock.Top,
            "bottom" => Dock.Bottom,
            "left" => Dock.Left,
            "right" => Dock.Right,
            _ => Dock.Left,
        });
    }

    private void ApplyCanvasBounds(Panel panel)
    {
        if (_control is null || panel is not Canvas || _bounds is not { } bounds)
        {
            return;
        }

        Canvas.SetLeft(_control, bounds.X);
        Canvas.SetTop(_control, bounds.Y);
    }
}
