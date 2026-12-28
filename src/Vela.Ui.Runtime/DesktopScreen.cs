using System.Buffers.Binary;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;
using Vela.App;

namespace Vela.Ui;

/// <summary>Turns the changes of an application into controls. The browser has the same code in <c>app.js</c>.</summary>
internal sealed class DesktopScreen
{
    private readonly DesktopAppInfo _info;
    private readonly Func<int, ViewEvent, string, int, bool> _handle;
    private readonly Action<Action> _protect;
    private readonly Dictionary<int, Part> _parts = [];
    private readonly ImageFileCache _images = new();
    private bool _isApplying;

    /// <param name="info">The description of the application.</param>
    /// <param name="handle">Receives what the user did, and returns whether the screen changed.</param>
    /// <param name="protect">Runs an action and reports its errors.</param>
    public DesktopScreen(DesktopAppInfo info, Func<int, ViewEvent, string, int, bool> handle, Action<Action> protect)
    {
        _info = info;
        _handle = handle;
        _protect = protect;
        _parts[0] = new Part(0, default, Root) { Content = Root };
    }

    /// <summary>The control that holds the outer view.</summary>
    public Panel Root { get; } = new();

    /// <summary>The title of the outer screen, if there is one.</summary>
    public TextBlock? Title => Root.Children is [{ Tag: Part part }] ? FindTitle(part) : null;

    /// <summary>Runs after an action of the user changed the screen.</summary>
    public Action? Handled { get; set; }

    public void Apply(ReadOnlySpan<byte> patch)
    {
        _isApplying = true;
        try
        {
            while (patch.Length > 0)
            {
                var operation = (PatchOperation)patch[0];
                patch = patch[1..];
                var id = Int(ref patch);
                if (operation == PatchOperation.Create)
                {
                    _parts[id] = Create(id, (ViewKind)patch[0]);
                    patch = patch[1..];
                    continue;
                }

                var part = _parts[id];
                switch (operation)
                {
                    case PatchOperation.Text: SetText(part, Text(ref patch)); break;
                    case PatchOperation.Value: SetValue(part, Text(ref patch)); break;
                    case PatchOperation.Number: SetNumber(part, Int(ref patch)); break;
                    case PatchOperation.Style: SetStyle(part, (ViewStyle)Int(ref patch)); break;
                    case PatchOperation.Options:
                        var options = new string[Int(ref patch)];
                        for (var index = 0; index < options.Length; index++)
                        {
                            options[index] = Text(ref patch);
                        }

                        ((ComboBox)part.Input!).ItemsSource = options;
                        ((ComboBox)part.Input!).SelectedIndex = -1;
                        break;
                    case PatchOperation.Insert:
                        var child = _parts[Int(ref patch)];
                        part.Content!.Children.Insert(Int(ref patch), child.Node);
                        break;
                    case PatchOperation.Detach: Detach(part); break;
                    case PatchOperation.Remove:
                        Detach(part);
                        Forget(part);
                        break;
                    default: throw new InvalidOperationException($"Unknown operation {operation}.");
                }
            }
        }
        finally
        {
            _isApplying = false;
        }
    }

    private static int Int(ref ReadOnlySpan<byte> patch)
    {
        var value = BinaryPrimitives.ReadInt32LittleEndian(patch);
        patch = patch[4..];
        return value;
    }

    private static string Text(ref ReadOnlySpan<byte> patch)
    {
        var length = Int(ref patch);
        var text = Encoding.UTF8.GetString(patch[..length]);
        patch = patch[length..];
        return text;
    }

    private static TextBlock? FindTitle(Part part)
    {
        if (part.Kind == ViewKind.Screen)
        {
            return part.Label;
        }

        foreach (var child in part.Content?.Children ?? [])
        {
            if (child.Tag is Part inner && FindTitle(inner) is { } title)
            {
                return title;
            }
        }

        return null;
    }

    private static void Detach(Part part) => (part.Node.Parent as Panel)?.Children.Remove(part.Node);

    private void Forget(Part part)
    {
        _parts.Remove(part.Id);
        foreach (var child in part.Content?.Children ?? [])
        {
            Forget((Part)child.Tag!);
        }
    }

    /// <summary>Sends what the user did. The changes that <see cref="Apply"/> makes are not from the user.</summary>
    private void Send(int id, ViewEvent kind, string text = "", int number = 0)
    {
        if (!_isApplying)
        {
            _protect(() =>
            {
                if (_handle(id, kind, text, number))
                {
                    Handled?.Invoke();
                }
            });
        }
    }

    private Part Create(int id, ViewKind kind)
    {
        var part = kind switch
        {
            ViewKind.Screen => CreateScreen(id),
            ViewKind.Column => Container(new StackPanel { Spacing = 14 }),
            ViewKind.Row => Container(new DesktopRow()),
            ViewKind.Card => CreateCard(),
            ViewKind.Heading => Label(new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Classes = { "v-heading" } }),
            ViewKind.Text => Label(new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "v-text" } }),
            ViewKind.Button => CreateButton(id),
            ViewKind.Input => CreateInput(id),
            ViewKind.Check => CreateCheck(id),
            ViewKind.Select => CreateSelect(id),
            ViewKind.Image => CreateImage(id),
            ViewKind.Link => CreateLink(id),
            ViewKind.Divider => new Part(id, kind, new Border { Classes = { "v-divider" }, Margin = new Thickness(0, 4) }),
            ViewKind.Progress => new Part(id, kind, new ProgressBar { Maximum = 100, MinHeight = 8, CornerRadius = new CornerRadius(4) }),
            _ => new Part(id, kind, new Panel { IsVisible = false })
        };
        part.Node.Tag = part;
        if (kind == ViewKind.Heading)
        {
            AutomationProperties.SetHeadingLevel(part.Node, 2);
        }

        return part;

        Part Container(Panel panel) => new(id, kind, panel) { Content = panel };

        Part Label(TextBlock label) => new(id, kind, label) { Label = label };

        Part CreateCard()
        {
            var content = new StackPanel { Spacing = 12 };
            return new Part(id, kind, new Border { Classes = { "v-card" }, Child = content }) { Content = content };
        }
    }

    private Part CreateScreen(int id)
    {
        var title = new TextBlock { Classes = { "v-title" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Focusable = true, FocusAdorner = null };
        AutomationProperties.SetHeadingLevel(title, 1);
        var back = new Button
        {
            Classes = { "v-button", "v-muted" }, IsVisible = false, Width = 40, Padding = default, Margin = new Thickness(-8, 0, 6, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Content = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M 8,0 L 0,8 L 8,16"), StrokeThickness = 2, StrokeLineCap = PenLineCap.Round,
                [!Avalonia.Controls.Shapes.Shape.StrokeProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("VelaText")
            }
        };
        AutomationProperties.SetName(back, _info.Back);
        ToolTip.SetTip(back, _info.Back);
        back.Click += (_, _) => Send(id, ViewEvent.Action);
        DockPanel.SetDock(back, Dock.Left);
        var content = new StackPanel { Spacing = 14 };
        return new Part(id, ViewKind.Screen, new StackPanel { Spacing = 16, Children = { new DockPanel { MinHeight = 40, Children = { back, title } }, content } })
        {
            Label = title, Back = back, Content = content
        };
    }

    // A text as the content of a button loses its underscores, because they mark access keys. A text block keeps them.
    private static TextBlock Caption() => new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    private Part CreateButton(int id)
    {
        var label = Caption();
        var button = new Button
        {
            Classes = { "v-button" }, Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        button.Click += (_, _) => Send(id, ViewEvent.Action);
        return new Part(id, ViewKind.Button, button) { Label = label, Input = button };
    }

    private Part CreateInput(int id)
    {
        var box = new TextBox { NewLine = "\n", VerticalContentAlignment = VerticalAlignment.Center };
        var part = Labeled(id, ViewKind.Input, box);
        box.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.TextProperty)
            {
                // A pasted text can have the line endings of Windows.
                Send(id, ViewEvent.Text, (box.Text ?? "").Replace("\r\n", "\n", StringComparison.Ordinal));
            }
        };
        // Enter adds a line to a text of several lines, so there it needs the control key.
        box.AddHandler(InputElement.KeyDownEvent, (_, pressed) =>
        {
            if (pressed.Key == Key.Enter && part.Style.HasFlag(ViewStyle.HasAction)
                && (!box.AcceptsReturn || (pressed.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0))
            {
                pressed.Handled = true;
                Send(id, ViewEvent.Action);
            }
        }, RoutingStrategies.Tunnel);
        return part;
    }

    private Part CreateCheck(int id)
    {
        var label = Caption();
        var box = new CheckBox { Content = label, VerticalContentAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
        box.PropertyChanged += (_, change) =>
        {
            if (change.Property == ToggleButton.IsCheckedProperty)
            {
                Send(id, ViewEvent.Number, "", box.IsChecked == true ? 1 : 0);
            }
        };
        return new Part(id, ViewKind.Check, box) { Label = label, Input = box };
    }

    private Part CreateSelect(int id)
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        box.PropertyChanged += (_, change) =>
        {
            if (change.Property == SelectingItemsControl.SelectedIndexProperty && box.SelectedIndex >= 0)
            {
                Send(id, ViewEvent.Number, "", box.SelectedIndex);
            }
        };
        return Labeled(id, ViewKind.Select, box);
    }

    private static Part Labeled(int id, ViewKind kind, Control input)
    {
        var label = new TextBlock { Classes = { "v-label" }, TextWrapping = TextWrapping.Wrap };
        return new Part(id, kind, new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Bottom, Children = { label, input } }) { Label = label, Input = input };
    }

    private static Part CreateImage(int id)
    {
        // The description takes the place of an image that is not available.
        var label = new TextBlock { Classes = { "v-label" }, TextWrapping = TextWrapping.Wrap };
        var image = new Image { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
        return new Part(id, ViewKind.Image, new Panel { HorizontalAlignment = HorizontalAlignment.Left, Children = { label, image } }) { Label = label, Image = image };
    }

    private static Part CreateLink(int id)
    {
        var label = Caption();
        label.TextDecorations = TextDecorations.Underline;
        var link = new HyperlinkButton { Content = label, IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        return new Part(id, ViewKind.Link, link) { Label = label };
    }

    private static void SetText(Part part, string text)
    {
        if (part.Label is not { } label)
        {
            return;
        }

        label.Text = text;
        if (part.Kind is ViewKind.Input or ViewKind.Select or ViewKind.Check)
        {
            label.IsVisible = text.Length > 0;
        }

        if ((part.Input ?? part.Image as Control ?? part.Node as HyperlinkButton) is { } control)
        {
            AutomationProperties.SetName(control, text);
        }
    }

    private void SetValue(Part part, string value)
    {
        if (part.Input is TextBox box)
        {
            if (box.Text != value)
            {
                box.Text = value;
            }
        }
        else if (part.Node is HyperlinkButton link)
        {
            // The system opens a file or a program with the same call, so only these addresses are allowed. An address without
            // a scheme, such as "//server/file", becomes a file here.
            link.NavigateUri = Uri.TryCreate(value, UriKind.Absolute, out var address) && address.Scheme is "https" or "http" or "mailto" or "tel" ? address : null;
            link.IsEnabled = link.NavigateUri is not null;
        }
        else if (part.Image is { } image)
        {
            part.Address = value;
            image.Source = null;
            part.Label!.IsVisible = true;
            _ = ShowImageAsync(part, value);
        }
    }

    private static void SetNumber(Part part, int number)
    {
        switch (part.Node)
        {
            case CheckBox box: box.IsChecked = number != 0; break;
            case ProgressBar bar:
                bar.IsIndeterminate = number < 0;
                bar.Value = Math.Max(number, 0);
                break;
            default: ((ComboBox)part.Input!).SelectedIndex = number; break;
        }
    }

    private static void SetStyle(Part part, ViewStyle style)
    {
        part.Style = style;
        part.Node.Classes.Set("v-primary", style.HasFlag(ViewStyle.Primary));
        part.Node.Classes.Set("v-danger", style.HasFlag(ViewStyle.Danger));
        part.Node.Classes.Set("v-muted", style.HasFlag(ViewStyle.Muted));
        part.Node.SetValue(DesktopRow.GrowProperty, style.HasFlag(ViewStyle.Grow));
        if (part.Input is { } input)
        {
            input.IsEnabled = !style.HasFlag(ViewStyle.Disabled);
        }

        if (part.Back is { } back)
        {
            back.IsVisible = style.HasFlag(ViewStyle.HasAction);
        }

        if (part.Input is TextBox box)
        {
            var isMultiline = style.HasFlag(ViewStyle.Multiline);
            box.AcceptsReturn = isMultiline;
            box.TextWrapping = isMultiline ? TextWrapping.Wrap : TextWrapping.NoWrap;
            box.MinHeight = isMultiline ? 96 : 40;
            box.MaxHeight = isMultiline ? 420 : double.PositiveInfinity;
            box.VerticalContentAlignment = isMultiline ? VerticalAlignment.Top : VerticalAlignment.Center;
            box.PasswordChar = style.HasFlag(ViewStyle.Password) && !isMultiline ? '•' : default;
            TextInputOptions.SetContentType(box, style.HasFlag(ViewStyle.Password) ? TextInputContentType.Password
                : style.HasFlag(ViewStyle.Email) ? TextInputContentType.Email
                : style.HasFlag(ViewStyle.Number) ? TextInputContentType.Number : TextInputContentType.Normal);
        }
    }

    private async Task ShowImageAsync(Part part, string address)
    {
        try
        {
            if (address.Length > 0 && await Task.Run(() => LoadImageAsync(address)) is { } bitmap)
            {
                // The program can have chosen another image in the meantime.
                if (part.Address == address)
                {
                    part.Image!.Source = bitmap;
                    part.Label!.IsVisible = false;
                }
                else
                {
                    bitmap.Dispose();
                }
            }
        }
        catch (Exception exception)
        {
            // The message of the system can repeat the address, so only the ones of this class are shown.
            var reason = exception switch
            {
                InvalidDataException => exception.Message,
                HttpRequestException { StatusCode: { } status } => $"The server answered {(int)status}.",
                _ => exception.GetType().Name
            };
            AppHost.Current.Report($"The image '{AddressForLog(address)}' was not shown: {reason}");
        }
    }

    /// <summary>Returns an address without its user, query and fragment, which can carry a key. A <c>data:</c> address is the image itself.</summary>
    internal static string AddressForLog(string address)
    {
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
        {
            return uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
        }

        // Only the name of a file is left. Any other address stays out, because its parts are not known.
        var scheme = address.IndexOf(':', StringComparison.Ordinal);
        return address.StartsWith("//", StringComparison.Ordinal) ? "//" : scheme >= 0 ? address[..(scheme + 1)] : address.Split('?', '#')[0];
    }

    private async Task<Bitmap?> LoadImageAsync(string address)
    {
        if (address.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var start = address.IndexOf(";base64,", StringComparison.OrdinalIgnoreCase);
            return start < 0 ? null : Decode(Convert.FromBase64String(address[(start + 8)..]));
        }

        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            return Decode(await DesktopHost.Client.GetByteArrayAsync(uri).ConfigureAwait(false));
        }

        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_info.Files ?? AppContext.BaseDirectory));
        var file = Path.GetFullPath(Path.Combine(folder, Uri.UnescapeDataString(address)));
        // An address can come from data, which must not choose any file of the computer.
        return file.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? Decode(await _images.ReadAsync(file).ConfigureAwait(false))
            : throw new InvalidDataException("It is outside the folder of the application.");

    }

    /// <summary>Reads an image. A small file can describe one that needs more memory than the computer has, so its size is checked first.</summary>
    /// <exception cref="InvalidDataException">The image is too large, or its format is not supported.</exception>
    internal static Bitmap Decode(byte[] bytes)
    {
        const int Side = 4096;
        const long Pixels = 64 * 1024 * 1024;
        using var stream = new MemoryStream(bytes);
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("Its format is not supported.");
        var (width, height) = (codec.Info.Width, codec.Info.Height);
        var scale = Math.Min(1f, (float)Side / Math.Max(width, height));
        // Some formats can be read at a smaller size. The others need the memory of the whole image.
        var read = codec.GetScaledDimensions(scale);
        if ((long)read.Width * read.Height > Pixels)
        {
            throw new InvalidDataException($"It has {width} × {height} pixels, which is too many.");
        }

        return scale == 1 ? new Bitmap(stream) : width >= height ? Bitmap.DecodeToWidth(stream, Side) : Bitmap.DecodeToHeight(stream, Side);
    }

    /// <summary>The controls of one view.</summary>
    private sealed class Part(int id, ViewKind kind, Control node)
    {
        public int Id { get; } = id;

        public ViewKind Kind { get; } = kind;

        /// <summary>The control that is inserted into its parent.</summary>
        public Control Node { get; } = node;

        public TextBlock? Label { get; init; }

        /// <summary>The control that accepts input.</summary>
        public Control? Input { get; init; }

        /// <summary>Where the views inside this one go.</summary>
        public Panel? Content { get; init; }

        public Button? Back { get; init; }

        public Image? Image { get; init; }

        public string Address { get; set; } = "";

        public ViewStyle Style { get; set; }
    }
}
