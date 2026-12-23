using System.Buffers.Binary;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vela.App;
using Vela.Runtime;

namespace Vela.Ui.Runtime.Tests;

/// <summary>Runs applications in real windows that no screen shows.</summary>
public sealed class DesktopAppTests : IDisposable
{
    private static readonly DesktopAppInfo Info = new("org.vela.test", "Test", "#2456c8", "#ffffff", "#2456c8", "#8fb0ff", "Back");
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(DesktopAppTests));
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("vela-desktop-");

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure(static () => new DesktopApplication(Info)).UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    public void Dispose() => _directory.Delete(recursive: true);

    private sealed record State(string Text = "", bool IsChecked = false, int Choice = 1, string Note = "", bool HasDetail = false, bool IsReversed = false, bool IsMultiline = false, string Number = "");

    private static State Update(State state, string action, AppScope<string> scope)
    {
        var split = action.IndexOf(':', StringComparison.Ordinal);
        var (name, value) = split < 0 ? (action, "") : (action[..split], action[(split + 1)..]);
        switch (name)
        {
            case "text": return state with { Text = value };
            case "number": return value.All(char.IsAsciiDigit) ? state with { Number = value } : state;
            case "check": return state with { IsChecked = value == "1" };
            case "choose": return state with { Choice = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture) };
            case "submit": return state with { Note = "sent " + state.Text, Text = "" };
            case "open": return state with { HasDetail = true };
            case "back": return state with { HasDetail = false };
            case "turn": return state with { IsReversed = !state.IsReversed };
            case "lines": return state with { IsMultiline = value == "1" };
            case "fail": throw new InvalidOperationException("broken");
            case "later":
                scope.After(1, "submit");
                return state;
            default: throw new InvalidOperationException(action);
        }
    }

    private static View Show(State state)
    {
        if (state.HasDetail)
        {
            return VelaView.Screen("Detail", Views(VelaView.Text("One")), "back");
        }

        var input = VelaView.Input("Text", state.Text, static text => "text:" + text).On("submit");
        View first = VelaView.Input("First", "1", static text => "text:" + text).Key("first"), second = VelaView.Input("Second", "2", static text => "text:" + text).Key("second");
        return VelaView.Screen("Main", Views(
            VelaView.Text(state.Note),
            state.IsMultiline ? input.Multiline() : input,
            VelaView.Input("Number", state.Number, static text => "number:" + text).Numeric(),
            VelaView.Row(Views(VelaView.Check("Lines", state.IsMultiline, static on => on ? "lines:1" : "lines:0"), VelaView.Check("Never_1", false, static on => "text:" + on))),
            VelaView.Select("Size", new VelaVector<string>(["S", "M", "L"]), state.Choice, static index => "choose:" + index),
            VelaView.Row(state.IsReversed ? Views(second, first) : Views(first, second)),
            VelaView.Row(Views(VelaView.Button("Open_it", "open").Primary(), VelaView.Button("Turn", "turn"), VelaView.Button("Fail", "fail").Danger(), VelaView.Button("Later", "later"), VelaView.Button("Off", "fail").Enabled(false))),
            VelaView.Progress(-1), VelaView.Progress(30), VelaView.Divider(), VelaView.Empty(),
            VelaView.Link("Site", "https://example.com"), VelaView.Link("Unsafe", "javascript:x")
        ));
    }

    private static VelaVector<View> Views(params View[] views) => new(views);

    private Task Run(Action<Window, AppSession<State, string>> test, State? state = null) => Session.Dispatch(() =>
    {
        AppHost.Current = new DesktopHost(Info, _directory.FullName);
        var session = new AppSession<State, string>(state ?? new State(), Update, Show, default);
        var window = ((DesktopHost)AppHost.Current).CreateWindow(session);
        window.Show();
        try
        {
            test(window, session);
        }
        finally
        {
            window.Close();
        }
    }, CancellationToken.None);

    private static T Find<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => Avalonia.Automation.AutomationProperties.GetName(control) == name);

    private static void Click(Window window, Control control)
    {
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
    }

    [Fact]
    public Task TypingAndEnterReachTheProgram() => Run(static (window, session) =>
    {
        var box = Find<TextBox>(window, "Text");
        box.Focus();
        window.KeyTextInput("ab");
        window.KeyTextInput("ñ");
        Assert.Equal("abñ", session.State.Text);
        Assert.Equal(3, box.CaretIndex);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal("sent abñ", session.State.Note);
        Assert.Equal("", box.Text);
        Assert.True(box.IsFocused);
    });

    [Fact]
    public Task AnInputShowsWhatTheProgramAccepts() => Run(static (window, session) =>
    {
        var box = Find<TextBox>(window, "Number");
        box.Focus();
        window.KeyTextInput("1");
        window.KeyTextInput("x");
        window.KeyTextInput("2");
        Assert.Equal("12", session.State.Number);
        Assert.Equal("12", box.Text);

        var never = Find<CheckBox>(window, "Never_1");
        Click(window, never);
        Assert.Equal("True", session.State.Text);
        Assert.False(never.IsChecked);
    });

    [Fact]
    public Task EnterAddsALineOnlyInATextOfSeveralLines() => Run(static (window, session) =>
    {
        Click(window, Find<CheckBox>(window, "Lines"));
        Assert.True(session.State.IsMultiline);
        var box = Find<TextBox>(window, "Text");
        box.Focus();
        window.KeyTextInput("a");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyTextInput("b");
        Assert.Equal("a\nb", session.State.Text);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        Assert.Equal("sent a\nb", session.State.Note);
    });

    [Fact]
    public Task AListSendsOnlyWhatTheUserChooses() => Run(static (window, session) =>
    {
        var box = Find<ComboBox>(window, "Size");
        Assert.Equal(1, box.SelectedIndex);
        box.SelectedIndex = 2;
        Assert.Equal(2, session.State.Choice);
    });

    [Fact]
    public Task MovedInputsKeepTheirControls() => Run(static (window, _) =>
    {
        var first = Find<TextBox>(window, "First");
        first.Text = "kept";
        Click(window, Find<Button>(window, "Turn"));
        Assert.Same(first, Find<TextBox>(window, "First"));
        window.UpdateLayout();
        Assert.True(first.TranslatePoint(default, window)!.Value.X > Find<TextBox>(window, "Second").TranslatePoint(default, window)!.Value.X);
    });

    [Fact]
    public Task AScreenChangesTheTitleAndCanGoBack() => Run(static (window, session) =>
    {
        Assert.Equal("Main", window.Title);
        Click(window, Find<Button>(window, "Open_it"));
        Assert.Equal("Detail", window.Title);
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Assert.Equal("Main", window.Title);
        Assert.False(session.State.HasDetail);

        Click(window, Find<Button>(window, "Open_it"));
        window.UpdateLayout();
        Click(window, Find<Button>(window, "Back"));
        Assert.Equal("Main", window.Title);
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Assert.Equal("Main", window.Title);
    });

    [Fact]
    public Task AnErrorInAnActionLeavesTheWindowOpen() => Run(static (window, session) =>
    {
        Click(window, Find<Button>(window, "Fail"));
        Assert.True(window.IsVisible);
        Click(window, Find<Button>(window, "Turn"));
        Assert.True(session.State.IsReversed);
        Assert.False(Find<Button>(window, "Off").IsEnabled);
    });

    [Fact]
    public Task OnlySafeLinksOpen() => Run(static (window, _) =>
    {
        Assert.Equal(new Uri("https://example.com"), Find<HyperlinkButton>(window, "Site").NavigateUri);
        Assert.Null(Find<HyperlinkButton>(window, "Unsafe").NavigateUri);
        Assert.False(Find<HyperlinkButton>(window, "Unsafe").IsEnabled);
    });

    // The system would open these as files or programs.
    [Theory]
    [InlineData("//server/share/program.exe")]
    [InlineData(@"\\server\share\program.exe")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/notepad.exe")]
    public Task ALinkCannotOpenAFile(string address) => Session.Dispatch(() =>
    {
        AppHost.Current = new DesktopHost(Info, _directory.FullName);
        var window = ((DesktopHost)AppHost.Current).CreateWindow(new AppSession<State, string>(new State(), Update, _ => VelaView.Link("File", address), default));
        window.Show();
        Assert.Null(Find<HyperlinkButton>(window, "File").NavigateUri);
        window.Close();
    }, CancellationToken.None);

    [Theory]
    [InlineData("https://ada:secret@example.com/a.png?key=1#b", "https://example.com/a.png")]
    [InlineData("data:image/png;base64,AAAA", "data:")]
    [InlineData("images/a.png?key=1 2", "images/a.png")]
    [InlineData("https://ada:sec?ret@example.com:bad/a.png", "https:")]
    [InlineData("//ada:secret@example.com/a.png", "//")]
    public void TheLogDoesNotShowTheKeysOfAnAddress(string address, string expected) =>
        Assert.Equal(expected, DesktopScreen.AddressForLog(address));

    [Fact]
    public Task AnImageWithTooManyPixelsIsNotRead() => Session.Dispatch(() =>
    {
        Assert.Contains("30000 × 30000", Assert.Throws<InvalidDataException>(() => DesktopScreen.Decode(Bmp(30_000, 30_000, hasPixels: false))).Message, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => DesktopScreen.Decode([1, 2, 3]));
        using var small = DesktopScreen.Decode(Bmp(12, 5, hasPixels: true));
        using var wide = DesktopScreen.Decode(Bmp(8192, 4, hasPixels: true));
        using var high = DesktopScreen.Decode(Bmp(4, 8192, hasPixels: true));
        Assert.Equal((new PixelSize(12, 5), new PixelSize(4096, 2), new PixelSize(2, 4096)), (small.PixelSize, wide.PixelSize, high.PixelSize));
    }, CancellationToken.None);

    private static byte[] Bmp(int width, int height, bool hasPixels)
    {
        const int Header = 54;
        var row = ((width * 3) + 3) / 4 * 4;
        var bytes = new byte[Header + (hasPixels ? row * height : 0)];
        "BM"u8.CopyTo(bytes);
        foreach (var (offset, value) in new[] { (2, Header + (row * height)), (10, Header), (14, 40), (18, width), (22, height), (26, 1 | (24 << 16)), (34, row * height) })
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
        }

        return bytes;
    }

    [Fact]
    public Task DelayedActionsUpdateTheWindow() => Run(static (window, session) =>
    {
        Click(window, Find<Button>(window, "Later"));
        for (var attempt = 0; session.State.Note.Length == 0 && attempt < 500; attempt++)
        {
            Thread.Sleep(2);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), static block => block.Text == "sent ");
    });

    [Fact]
    public Task WorkThatEndsBeforeTheWindowIsNotLost() => Session.Dispatch(() =>
    {
        AppHost.Current = new DesktopHost(Info, _directory.FullName);
        var session = new AppSession<State, string>(new State(), static (state, action, scope) =>
        {
            if (action == "start")
            {
                scope.Perform(Task.FromResult("text:ready"), static next => next);
                return state;
            }

            return Update(state, action, scope);
        }, Show, Option.Some("start"));
        Assert.Equal("", session.State.Text);
        var window = ((DesktopHost)AppHost.Current).CreateWindow(session);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("ready", Find<TextBox>(window, "Text").Text);
        window.Close();
    }, CancellationToken.None);

    [Fact]
    public Task ImagesOfTheFolderAreShownAndOthersAreNot() => Session.Dispatch(async () =>
    {
        var folder = Directory.CreateDirectory(Path.Combine(_directory.FullName, "app"));
        var image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        await File.WriteAllBytesAsync(Path.Combine(folder.FullName, "in.png"), image);
        await File.WriteAllBytesAsync(Path.Combine(_directory.FullName, "out.png"), image);

        var errors = new StringWriter();
        var original = Console.Error;
        Console.SetError(TextWriter.Synchronized(errors));
        try
        {
            AppHost.Current = new DesktopHost(Info with { Files = folder.FullName }, _directory.FullName);
            var session = new AppSession<State, string>(new State(), Update, static _ => VelaView.Column(Views(VelaView.Image("in.png", "Inside"), VelaView.Image("../out.png", "Outside"))), default);
            var window = ((DesktopHost)AppHost.Current).CreateWindow(session);
            window.Show();
            for (var attempt = 0; (errors.ToString().Length == 0 || Find<Image>(window, "Inside").Source is null) && attempt < 500; attempt++)
            {
                await Task.Delay(2);
            }

            Assert.NotNull(Find<Image>(window, "Inside").Source);
            Assert.Null(Find<Image>(window, "Outside").Source);
            Assert.Contains("outside the folder", errors.ToString(), StringComparison.Ordinal);
            window.Close();
        }
        finally
        {
            Console.SetError(original);
        }
    }, CancellationToken.None);

    [Fact]
    public void StoredTextsSurviveAndCanBeRemoved()
    {
        var host = new DesktopHost(Info, _directory.FullName);
        Assert.Null(host.Load("a/b"));
        Assert.True(host.Save("a/b", "ñ\n1"));
        Assert.Equal("ñ\n1", new DesktopHost(Info, _directory.FullName).Load("a/b"));
        Assert.True(host.Save("a/b", null));
        Assert.Null(host.Load("a/b"));
    }

    [Fact]
    public async Task ARequestNeedsAFullAddress()
    {
        var host = new DesktopHost(Info, _directory.FullName);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => host.SendAsync(new AppRequest("GET", "api/tasks", "", [], 1000)));
        Assert.Contains("https://", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARequestSendsHeadersAndReturnsAnyStatus()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var address = $"http://{listener.LocalEndpoint}/tasks";
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            var buffer = new byte[4096];
            var request = "";
            while (!request.EndsWith("{\"a\":\"ñ\"}", StringComparison.Ordinal))
            {
                request += System.Text.Encoding.UTF8.GetString(buffer, 0, await stream.ReadAsync(buffer));
            }

            await stream.WriteAsync("HTTP/1.1 422 No\r\nContent-Type: text/plain; charset=iso-8859-1\r\nContent-Length: 5\r\nConnection: close\r\n\r\nmal\u00f1"u8.ToArray());
            return request;
        });
        var host = new DesktopHost(Info, _directory.FullName);
        var response = await host.SendAsync(new AppRequest("PATCH", address, "{\"a\":\"ñ\"}", [new("Content-Type", "application/json"), new("X-Name", "Ada")], 5000));
        Assert.Equal(new AppResponse(422, "malñ"), response);
        var text = await server;
        Assert.StartsWith("PATCH /tasks HTTP/1.1\r\n", text, StringComparison.Ordinal);
        Assert.Contains("Content-Type: application/json\r\n", text, StringComparison.Ordinal);
        Assert.Contains("X-Name: Ada\r\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARequestWithoutAnAnswerEndsInTime()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var host = new DesktopHost(Info, _directory.FullName);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => host.SendAsync(new AppRequest("GET", $"http://{listener.LocalEndpoint}/", "", [], 50)));
        Assert.Equal("The server did not answer in 50 ms.", error.Message);
    }

    [Theory]
    [InlineData(700, 1)]
    [InlineData(250, 2)]
    public Task ARowWrapsAndSharesTheFreeSpace(double width, int lines) => Session.Dispatch(() =>
    {
        var row = new DesktopRow { Width = width, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        Control[] children = [new Border { Width = 60, Height = 20 }, new Border { Height = 30 }, new Border { IsVisible = false, Width = 500 }, new Border { Height = 30 }];
        children[1].SetValue(DesktopRow.GrowProperty, true);
        children[3].SetValue(DesktopRow.GrowProperty, true);
        row.Children.AddRange(children);
        var window = new Window { Width = 800, Height = 400, Content = row };
        window.Show();
        window.UpdateLayout();
        Assert.Equal((lines * 30) + ((lines - 1) * 10), row.Bounds.Height);
        Assert.Equal(width, children[3].Bounds.Right, 0.5);
        Assert.Equal(lines == 1 ? 310 : 180, children[1].Bounds.Width, 0.5);
        window.Close();
    }, CancellationToken.None);
}
