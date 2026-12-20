using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Vela.Ui;

/// <summary>Factories and operations for advanced Vela GUI composition.</summary>
public static partial class VelaGuiComponents
{
    /// <summary>Adds a layout panel. Supported layouts are column, row, wrap, dock, and canvas.</summary>
    public static GuiControl AddPanel(GuiForm form, string layout, int spacing, int x, int y, int width, int height)
    {
        _ = x;
        _ = y;
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(layout);
        var normalized = layout.Trim().ToLowerInvariant();
        if (form.IsHeadless)
        {
            return form.AddControl("panel", normalized, null);
        }

        Panel panel = normalized switch
        {
            "row" => new StackPanel { Orientation = Orientation.Horizontal, Spacing = Math.Max(0, spacing) },
            "wrap" or "grid" => new WrapPanel(),
            "dock" => new DockPanel { LastChildFill = true },
            "canvas" => new Canvas(),
            _ => new StackPanel { Orientation = Orientation.Vertical, Spacing = Math.Max(0, spacing) },
        };
        panel.MinWidth = Math.Max(0, width);
        panel.MinHeight = Math.Max(0, height);
        var handle = form.AddControl("panel", normalized, panel);
        handle.SetContainerPanel(panel);
        return handle;
    }

    /// <summary>Adds a titled group container.</summary>
    public static GuiControl AddGroupBox(GuiForm form, string title, int x, int y, int width, int height)
    {
        _ = x;
        _ = y;
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(title);
        if (form.IsHeadless)
        {
            return form.AddControl("groupbox", title, null);
        }

        var inner = new StackPanel { Orientation = Orientation.Vertical, Spacing = 8 };
        var outer = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = title, FontWeight = FontWeight.SemiBold },
                inner,
            },
        };
        var border = new Border
        {
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10),
            MinWidth = Math.Max(40, width),
            MinHeight = Math.Max(40, height),
            Child = outer,
        };
        var handle = form.AddControl("groupbox", title, border);
        handle.SetContainerPanel(inner);
        return handle;
    }

    /// <summary>Adds an empty tabs control.</summary>
    public static GuiControl AddTabs(GuiForm form, int x, int y, int width, int height)
    {
        _ = x;
        _ = y;
        ArgumentNullException.ThrowIfNull(form);
        if (form.IsHeadless)
        {
            return form.AddControl("tabs", string.Empty, null);
        }

        var handle = form.AddControl("tabs", string.Empty, new TabControl
        {
            MinWidth = Math.Max(80, width),
            MinHeight = Math.Max(80, height),
        });
        handle.InitializeTabs();
        return handle;
    }

    /// <summary>Adds a tree view.</summary>
    public static GuiControl AddTree(GuiForm form, int x, int y, int width, int height)
    {
        _ = x;
        _ = y;
        ArgumentNullException.ThrowIfNull(form);
        if (form.IsHeadless)
        {
            return form.AddControl("tree", string.Empty, null);
        }

        var handle = form.AddControl("tree", string.Empty, new TreeView
        {
            MinWidth = Math.Max(80, width),
            MinHeight = Math.Max(80, height),
        });
        handle.InitializeTree();
        return handle;
    }

    /// <summary>Adds a non-visual UI-thread timer component. It does not start until TimerStart is called.</summary>
    public static GuiControl AddTimer(GuiForm form, int intervalMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(form);
        var handle = form.AddControl("timer", string.Empty, null);
        handle.InitializeTimer(intervalMilliseconds, createNativeTimer: !form.IsHeadless);
        return handle;
    }

    /// <summary>Moves a control into a panel or group box.</summary>
    public static void PanelAdd(GuiControl container, GuiControl child)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(child);
        child.AttachTo(container);
    }

    /// <summary>Sets how a control docks when its parent is a dock panel.</summary>
    public static void SetDock(GuiControl control, string dock)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(dock);
        control.SetDock(dock);
    }

    /// <summary>Adds a titled tab page containing an existing control, usually a panel.</summary>
    public static void TabsAdd(GuiControl tabs, string title, GuiControl child)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        tabs.AddTab(title, child);
    }

    /// <summary>Returns the selected tab index, or -1 when there are no tabs.</summary>
    public static int TabsSelected(GuiControl tabs)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        return tabs.SelectedTabIndex;
    }

    /// <summary>Selects a tab by index.</summary>
    public static bool TabsSelect(GuiControl tabs, int index)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        return tabs.SelectTab(index);
    }

    /// <summary>Registers a callback for tab selection changes.</summary>
    public static void OnTabChanged(GuiControl tabs, Action<int> handler)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        tabs.OnTabChanged(handler);
    }

    /// <summary>Adds a slash-separated tree path, creating intermediate nodes.</summary>
    public static void TreeAdd(GuiControl tree, string path)
    {
        ArgumentNullException.ThrowIfNull(tree);
        tree.TreeAdd(path);
    }

    /// <summary>Removes a tree node and its descendants.</summary>
    public static bool TreeRemove(GuiControl tree, string path)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return tree.TreeRemove(path);
    }

    /// <summary>Expands a tree node and its ancestors.</summary>
    public static bool TreeExpand(GuiControl tree, string path)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return tree.TreeExpand(path);
    }

    /// <summary>Selects a tree node by slash-separated path.</summary>
    public static bool TreeSelect(GuiControl tree, string path)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return tree.TreeSelect(path);
    }

    /// <summary>Returns the selected tree path, or empty text.</summary>
    public static string TreeSelected(GuiControl tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return tree.TreeSelected();
    }

    /// <summary>Removes every tree node.</summary>
    public static void TreeClear(GuiControl tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        tree.TreeClear();
    }

    /// <summary>Registers a callback receiving the selected tree path.</summary>
    public static void OnTreeSelected(GuiControl tree, Action<string> handler)
    {
        ArgumentNullException.ThrowIfNull(tree);
        tree.OnTreeSelected(handler);
    }

    /// <summary>Registers a timer tick callback.</summary>
    public static void OnTimerTick(GuiControl timer, Action handler)
    {
        ArgumentNullException.ThrowIfNull(timer);
        timer.OnTimerTick(handler);
    }

    /// <summary>Starts a timer.</summary>
    public static void TimerStart(GuiControl timer)
    {
        ArgumentNullException.ThrowIfNull(timer);
        timer.StartTimer();
    }

    /// <summary>Stops a timer.</summary>
    public static void TimerStop(GuiControl timer)
    {
        ArgumentNullException.ThrowIfNull(timer);
        timer.StopTimer();
    }

    /// <summary>Returns whether a timer is running.</summary>
    public static bool TimerIsRunning(GuiControl timer)
    {
        ArgumentNullException.ThrowIfNull(timer);
        return timer.IsTimerRunning;
    }

    /// <summary>Changes a timer interval in milliseconds.</summary>
    public static void TimerSetInterval(GuiControl timer, int intervalMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(timer);
        timer.SetTimerInterval(intervalMilliseconds);
    }
}

/// <summary>Dialog, clipboard, dispatch, and styling operations for Vela GUI programs.</summary>
public static partial class VelaGuiComponents
{
    /// <summary>Shows a folder picker and returns the selected local path, or empty text.</summary>
    public static string OpenFolder(GuiForm form, string title)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(title);
        if (form.IsHeadless || form.Native is null)
        {
            return string.Empty;
        }

        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var folders = await form.Native.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
            }).ConfigureAwait(true);
            return folders.Count > 0 ? folders[0].TryGetLocalPath() ?? string.Empty : string.Empty;
        }).GetAwaiter().GetResult();
    }

    /// <summary>Shows a modal Yes/No confirmation dialog. Headless mode safely returns false.</summary>
    public static bool Confirm(GuiForm form, string title, string message)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);
        if (form.IsHeadless || form.Native is null)
        {
            Console.WriteLine($"[gui] confirm '{title}': {message} -> false (headless)");
            return false;
        }

        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var yes = new Button { Content = "Yes", MinWidth = 84, Margin = new Thickness(0, 0, 8, 0) };
            var no = new Button { Content = "No", MinWidth = 84 };
            var dialog = new Window
            {
                Title = title,
                Width = 460,
                Height = 170,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new StackPanel
                {
                    Margin = new Thickness(18),
                    Spacing = 16,
                    Children =
                    {
                        new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            HorizontalAlignment = HorizontalAlignment.Right,
                            Children = { yes, no },
                        },
                    },
                },
            };
            yes.Click += (_, _) => dialog.Close(true);
            no.Click += (_, _) => dialog.Close(false);
            return await dialog.ShowDialog<bool>(form.Native).ConfigureAwait(true);
        }).GetAwaiter().GetResult();
    }

    /// <summary>Copies text to the system clipboard, or to the form's headless clipboard.</summary>
    public static void ClipboardSet(GuiForm form, string text)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(text);
        if (form.IsHeadless || form.Native?.Clipboard is null)
        {
            form.HeadlessClipboard = text;
            return;
        }

        Dispatcher.UIThread.InvokeAsync(async () => await form.Native.Clipboard.SetTextAsync(text).ConfigureAwait(true))
            .GetAwaiter()
            .GetResult();
    }

    /// <summary>Reads text from the system clipboard, or from the form's headless clipboard.</summary>
    public static string ClipboardGet(GuiForm form)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (form.IsHeadless || form.Native?.Clipboard is null)
        {
            return form.HeadlessClipboard;
        }

        return Dispatcher.UIThread.InvokeAsync(async () => await form.Native.Clipboard.GetTextAsync().ConfigureAwait(true) ?? string.Empty)
            .GetAwaiter()
            .GetResult();
    }

    /// <summary>Runs work synchronously on the UI thread.</summary>
    public static void Invoke(GuiForm form, Action action)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(action);
        if (form.IsHeadless || Dispatcher.UIThread.CheckAccess())
        {
            action();
            return;
        }

        Dispatcher.UIThread.Invoke(action);
    }

    /// <summary>Queues work asynchronously on the UI thread.</summary>
    public static void BeginInvoke(GuiForm form, Action action)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(action);
        if (form.IsHeadless)
        {
            action();
            return;
        }

        Dispatcher.UIThread.Post(action);
    }

    /// <summary>Moves keyboard focus to a control.</summary>
    public static void Focus(GuiControl control)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.FocusControl();
    }

    /// <summary>Sets a control tooltip.</summary>
    public static void SetToolTip(GuiControl control, string text)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetToolTip(text);
    }

    /// <summary>Sets a control's size and, inside a canvas panel, its position.</summary>
    public static void SetBounds(GuiControl control, int x, int y, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetBounds(x, y, width, height);
    }

    /// <summary>Sets a control's outer margin.</summary>
    public static void SetMargin(GuiControl control, int left, int top, int right, int bottom)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetMargin(left, top, right, bottom);
    }

    /// <summary>Sets a control's font size.</summary>
    public static void SetFontSize(GuiControl control, int size)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetFontSize(size);
    }

    /// <summary>Sets a control's foreground color using an Avalonia color value such as #2563EB.</summary>
    public static void SetForeground(GuiControl control, string color)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetForeground(color);
    }

    /// <summary>Sets a panel, border, or content control's background color.</summary>
    public static void SetBackground(GuiControl control, string color)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetBackground(color);
    }
}
