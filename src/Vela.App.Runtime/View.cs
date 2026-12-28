using Vela.Runtime;

namespace Vela.App;

/// <summary>What a <see cref="View"/> shows. The numbers are part of the format that every host reads.</summary>
internal enum ViewKind : byte
{
    Column = 1,
    Row = 2,
    Card = 3,
    Screen = 4,
    Heading = 5,
    Text = 6,
    Button = 7,
    Input = 8,
    Check = 9,
    Select = 10,
    Image = 11,
    Link = 12,
    Divider = 13,
    Progress = 14,
    Empty = 15
}

/// <summary>How a view looks and what it accepts. The numbers are part of the format that every host reads.</summary>
[Flags]
internal enum ViewStyle
{
    None = 0,
    Primary = 1,
    Danger = 2,
    Muted = 4,
    Grow = 8,
    Disabled = 16,
    Password = 32,
    Number = 64,
    Email = 128,
    Multiline = 256,

    /// <summary>The view has an action: a click, a submit, or going back.</summary>
    HasAction = 512
}

/// <summary>One part of a screen. A program describes the whole screen again after each action.</summary>
public sealed class View
{
    internal View(ViewKind kind, string text = "", string value = "")
    {
        Kind = kind;
        Text = text;
        Value = value;
    }

    internal ViewKind Kind { get; }

    /// <summary>The visible text, the label, or the title.</summary>
    internal string Text { get; }

    /// <summary>The text of an input, or an address.</summary>
    internal string Value { get; }

    /// <summary>The chosen option, the percentage, or 1 for a checked box.</summary>
    internal int Number { get; init; }

    internal ViewStyle Style { get; private set; }

    internal string? Name { get; private set; }

    internal VelaVector<View>? Children { get; init; }

    internal bool IsMemoized { get; private set; }

    // The wrapper owns the key and style. Never change a row or subtree the caller also uses elsewhere.
    internal View Snapshot(bool memoized)
    {
        var copy = (View)MemberwiseClone();
        copy.IsMemoized = memoized;
        return copy;
    }

    internal VelaVector<string>? Options { get; init; }

    internal object? Action { get; private set; }

    /// <summary>The function that turns a new value into an action. Its type depends on <see cref="Kind"/>.</summary>
    internal Delegate? Change { get; init; }

    /// <summary>Identifies the view among its siblings, so that it keeps its state when their order changes.</summary>
    public View Key(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
        return this;
    }

    /// <summary>Marks the most important action.</summary>
    public View Primary() => With(ViewStyle.Primary, true);

    /// <summary>Marks an action that destroys something, or a text that reports a problem.</summary>
    public View Danger() => With(ViewStyle.Danger, true);

    /// <summary>Shows less important content.</summary>
    public View Muted() => With(ViewStyle.Muted, true);

    /// <summary>Takes the space that the other views of a row leave.</summary>
    public View Grow() => With(ViewStyle.Grow, true);

    /// <summary>Accepts input or not.</summary>
    public View Enabled(bool isEnabled) => With(ViewStyle.Disabled, !isEnabled);

    /// <summary>Hides the characters of an input.</summary>
    public View Password() => With(ViewStyle.Password, true);

    /// <summary>Shows a numeric keyboard for an input. The text can still be any text.</summary>
    public View Numeric() => With(ViewStyle.Number, true);

    /// <summary>Shows a keyboard for email addresses.</summary>
    public View Email() => With(ViewStyle.Email, true);

    /// <summary>Accepts several lines in an input.</summary>
    public View Multiline() => With(ViewStyle.Multiline, true);

    /// <summary>Sets the action of a click, of the Enter key in an input, or of going back in a screen.</summary>
    public View On<TAction>(TAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Action = action;
        return With(ViewStyle.HasAction, true);
    }

    private View With(ViewStyle style, bool isSet)
    {
        Style = isSet ? Style | style : Style & ~style;
        return this;
    }
}

/// <summary>The functions of <c>vela.core.app</c> that create views.</summary>
public static class VelaView
{
    [ThreadStatic] internal static ViewCache? CurrentCache;

    /// <summary>Builds only the visible interval supplied by the application, preserving absolute row keys.</summary>
    public static View VirtualList(int count, int start, int visible, Func<int, View> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(visible);
        var size = Math.Min(visible, Math.Max(0, count - start));
        var children = new VelaVector<View>(size);
        for (var i = 0; i < size; i++)
        {
            var index = start + i;
            var view = row(index);
            children.Append(view.Name is null ? view.Snapshot(false).Key(index.ToString(System.Globalization.CultureInfo.InvariantCulture)) : view);
        }

        return Column(children);
    }

    /// <summary>Builds a subtree on demand. When hidden the factory is never invoked.</summary>
    public static View Lazy(bool visible, Func<View> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        return visible ? create() : Empty();
    }

    /// <summary>Reuses a subtree in this session while the caller's key and version remain equal.</summary>
    public static View Memo(string key, int version, Func<View> create, string site)
    {
        ArgumentNullException.ThrowIfNull(create);
        return CurrentCache is { } cache ? cache.Get((site, key), version, create) : create();
    }

    /// <summary>Shows views from top to bottom.</summary>
    public static View Column(VelaVector<View> children) => Container(ViewKind.Column, "", children);

    /// <summary>Shows views from side to side. They wrap when they do not fit.</summary>
    public static View Row(VelaVector<View> children) => Container(ViewKind.Row, "", children);

    /// <summary>Groups views inside a border.</summary>
    public static View Card(VelaVector<View> children) => Container(ViewKind.Card, "", children);

    /// <summary>Shows a title bar with a button to go back over the content.</summary>
    public static View Screen<TAction>(string title, VelaVector<View> children, TAction back) =>
        Screen(title, children).On(back);

    /// <summary>Shows a title bar over the content.</summary>
    public static View Screen(string title, VelaVector<View> children) => Container(ViewKind.Screen, title, children);

    /// <summary>Shows a title inside a screen.</summary>
    public static View Heading(string text) => Leaf(ViewKind.Heading, text);

    /// <summary>Shows a text.</summary>
    public static View Text(string text) => Leaf(ViewKind.Text, text);

    /// <summary>Shows a button.</summary>
    public static View Button<TAction>(string text, TAction action) => Leaf(ViewKind.Button, text).On(action);

    /// <summary>Shows a text box.</summary>
    public static View Input<TAction>(string label, string value, Func<string, TAction> change) =>
        Control(ViewKind.Input, label, value, 0, change);

    /// <summary>Shows a box that can be checked.</summary>
    public static View Check<TAction>(string label, bool isChecked, Func<bool, TAction> change) =>
        Control(ViewKind.Check, label, "", isChecked ? 1 : 0, change);

    /// <summary>Shows a list from which one option is chosen. Without a valid option, nothing is chosen.</summary>
    public static View Select<TAction>(string label, VelaVector<string> options, int selected, Func<int, TAction> change)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(change);
        return new View(ViewKind.Select, label)
        {
            Number = (uint)selected < (uint)options.Count ? selected : -1, Options = options, Change = change
        };
    }

    /// <summary>Shows an image. The description is read aloud, and shown when the image is not available.</summary>
    public static View Image(string address, string description)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(description);
        return new View(ViewKind.Image, description, SafeAddress(address, allowsImageData: true));
    }

    /// <summary>Shows a link that opens outside the application.</summary>
    public static View Link(string text, string address)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(address);
        return new View(ViewKind.Link, text, SafeAddress(address, allowsImageData: false));
    }

    /// <summary>Separates two groups of views.</summary>
    public static View Divider() => new(ViewKind.Divider);

    /// <summary>Shows how much of a task is done, from 0 to 100. A negative number shows activity without an end.</summary>
    public static View Progress(int percentage) => new(ViewKind.Progress) { Number = Math.Clamp(percentage, -1, 100) };

    /// <summary>Shows nothing. It keeps the place of a view that appears later.</summary>
    public static View Empty() => new(ViewKind.Empty);

    private static View Leaf(ViewKind kind, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new View(kind, text);
    }

    private static View Container(ViewKind kind, string text, VelaVector<View> children)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(children);
        return new View(kind, text) { Children = children };
    }

    private static View Control(ViewKind kind, string label, string value, int number, Delegate change)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(change);
        return new View(kind, label, value) { Number = number, Change = change };
    }

    /// <summary>An address often comes from data, and <c>javascript:</c> would run code in the page.</summary>
    private static string SafeAddress(string address, bool allowsImageData)
    {
        var trimmed = address.AsSpan().Trim();
        foreach (var character in trimmed)
        {
            // Browsers ignore control characters inside a scheme, so "java\nscript:" would pass a plain comparison.
            if (char.IsControl(character))
            {
                return "";
            }
        }

        var end = trimmed.IndexOfAny(":/?#");
        if (end < 0 || trimmed[end] != ':')
        {
            // Windows reads "\\server\file" as a file of another computer.
            return trimmed.Contains('\\') ? "" : trimmed.ToString();
        }

        var scheme = trimmed[..end];
        return Is(scheme, "https") || Is(scheme, "http")
            || (!allowsImageData && (Is(scheme, "mailto") || Is(scheme, "tel")))
            || (allowsImageData && trimmed.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            ? trimmed.ToString() : "";

        static bool Is(ReadOnlySpan<char> scheme, string name) => scheme.Equals(name, StringComparison.OrdinalIgnoreCase);
    }
}
