using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Vela.App;

namespace Vela.Ui;

/// <summary>What the window of an application needs to know about it.</summary>
/// <param name="Id">The name that identifies its stored data.</param>
/// <param name="Title">The title before the first screen gives one.</param>
/// <param name="Color">The main color.</param>
/// <param name="TextColor">A color that can be read over <paramref name="Color"/>.</param>
/// <param name="LightAccent">The main color, dark enough for a text over a light background.</param>
/// <param name="DarkAccent">The main color, light enough for a text over a dark background.</param>
/// <param name="Back">The name of the button to go back, for screen readers.</param>
/// <param name="Files">The folder of the images, or <see langword="null"/> for the folder of the program.</param>
public sealed record DesktopAppInfo(string Id, string Title, string Color, string TextColor, string LightAccent, string DarkAccent, string Back, string? Files = null);

/// <summary>Shows applications of <c>vela.core.app</c> in a window.</summary>
public sealed class DesktopHost : AppHost
{
    // A server that sends more than this is not answering an application.
    private const int MaxResponseBytes = 64 * 1024 * 1024;

    private static readonly Lazy<HttpClient> SharedClient = new(static () => new HttpClient(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        // The addresses of a server can change while the application is open.
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    { MaxResponseContentBufferSize = MaxResponseBytes, Timeout = Timeout.InfiniteTimeSpan });

    private readonly DesktopAppInfo _info;
    private readonly FileStorage _storage;
    private readonly Lock _gate = new();

    /// <summary>The work that arrives before there is a window. Afterwards it is <see langword="null"/>.</summary>
    private List<Action>? _early = [];

    internal DesktopHost(DesktopAppInfo info, string directory)
    {
        _info = info;
        _storage = new FileStorage(directory);
    }

    /// <summary>Makes the applications of this process open a window.</summary>
    public static void Use(DesktopAppInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        Current = new DesktopHost(info, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), info.Id));
    }

    internal static HttpClient Client => SharedClient.Value;

    /// <inheritdoc />
    public override string Platform => "desktop";

    /// <inheritdoc />
    public override bool IsOnline => NetworkInterface.GetIsNetworkAvailable();

    /// <inheritdoc />
    public override string? Load(string name) => _storage.Load(name);

    /// <inheritdoc />
    public override bool Save(string name, string? text) => _storage.Save(name, text);

    /// <inheritdoc />
    public override void Post(Action work)
    {
        lock (_gate)
        {
            // Asking for the dispatcher before the platform is ready would leave the window without its message loop.
            if (_early is not null)
            {
                _early.Add(work);
                return;
            }
        }

        Dispatcher.UIThread.Post(() => Protect(work));
    }

    /// <inheritdoc />
    public override async Task<AppResponse> SendAsync(AppRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Uri.TryCreate(request.Address, UriKind.Absolute, out var address) || (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
        {
            throw new HttpRequestException($"The address '{request.Address}' must start with https:// or http://, because this application has no server of its own.");
        }

        using var limit = new CancellationTokenSource(request.TimeoutMilliseconds);
        using var message = new HttpRequestMessage(new HttpMethod(request.Method), address);
        if (request.Body.Length > 0)
        {
            message.Content = new StringContent(request.Body, Encoding.UTF8, "text/plain");
        }

        foreach (var (name, value) in request.Headers)
        {
            if (message.Headers.TryAddWithoutValidation(name, value))
            {
                continue;
            }

            // The headers that describe the body belong to it.
            message.Content ??= new ByteArrayContent([]);
            message.Content.Headers.Remove(name);
            if (!message.Content.Headers.TryAddWithoutValidation(name, value))
            {
                throw new HttpRequestException($"The header '{name}' is not valid.");
            }
        }

        try
        {
            using var response = await Client.SendAsync(message, limit.Token).ConfigureAwait(false);
            return new AppResponse((int)response.StatusCode, await ReadTextAsync(response.Content, limit.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            throw new HttpRequestException($"The server did not answer in {request.TimeoutMilliseconds} ms.");
        }
        catch (HttpRequestException exception)
        {
            throw new HttpRequestException($"The request failed: {exception.Message}", exception);
        }
    }

    /// <summary>Reads UTF-8 whatever the server declares, as a browser does.</summary>
    private static async Task<string> ReadTextAsync(HttpContent content, CancellationToken cancellation)
    {
        var bytes = await content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);
        return Encoding.UTF8.GetString(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? bytes.AsSpan(Encoding.UTF8.Preamble.Length) : bytes);
    }

    /// <inheritdoc />
    public override int Run(AppSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (VelaGui.Headless)
        {
            Console.WriteLine(session.Describe());
            return 0;
        }

        // The clipboard of Windows needs a thread of this kind, and an async main can arrive here on any other.
        if (!OperatingSystem.IsWindows() || Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return Open(session);
        }

        var result = 0;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = Open(session);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return failure is null ? result : throw new InvalidOperationException(failure.Message, failure);
    }

    private int Open(AppSession session)
    {
        using var lifetime = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnMainWindowClose };
        AppBuilder.Configure(() => new DesktopApplication(_info)).UsePlatformDetect().LogToTrace().SetupWithLifetime(lifetime);
        lifetime.MainWindow = CreateWindow(session);
        return lifetime.Start([]);
    }

    internal Window CreateWindow(AppSession session)
    {
        var window = new Window
        {
            Title = _info.Title, Width = 780, Height = 760, MinWidth = 320, MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            [!TemplatedControl.BackgroundProperty] = new DynamicResourceExtension("VelaPage")
        };
        using (var icon = System.Reflection.Assembly.GetEntryAssembly()?.GetManifestResourceStream("vela-icon.png"))
        {
            if (icon is not null)
            {
                window.Icon = new WindowIcon(icon);
            }
        }

        var screen = new DesktopScreen(_info, (id, kind, text, number) => session.Handle(id, kind, text, number), Protect);
        screen.Root.MaxWidth = 704;
        window.Content = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new Border { Padding = new Thickness(20, 20, 20, 32), Child = screen.Root }
        };

        void Show()
        {
            var hadFocus = window.FocusManager?.GetFocusedElement() is not null;
            screen.Apply(session.Tree.Patch);
            if (screen.Title is not { } title || title.Text == window.Title)
            {
                return;
            }

            window.Title = title.Text;
            // The control that the user pressed is gone, so the next screen starts at its title.
            if (hadFocus && window.FocusManager?.GetFocusedElement() is null or Window)
            {
                title.Focus();
            }
        }

        void Back()
        {
            if (session.GoBack())
            {
                Show();
            }
        }

        screen.Handled = Show;
        session.Changed = Show;
        window.KeyDown += (_, pressed) =>
        {
            if ((pressed.Key == Key.Left && pressed.KeyModifiers == KeyModifiers.Alt) || pressed.Key == Key.BrowserBack)
            {
                pressed.Handled = true;
                Protect(Back);
            }
        };
        window.PointerPressed += (_, pressed) =>
        {
            if (pressed.GetCurrentPoint(window).Properties.PointerUpdateKind == PointerUpdateKind.XButton1Pressed)
            {
                pressed.Handled = true;
                Protect(Back);
            }
        };
        Show();
        List<Action> early;
        lock (_gate)
        {
            early = _early ?? [];
            _early = null;
        }

        early.ForEach(Post);
        return window;
    }

    /// <summary>An error in one action must not close the window, as it does not close a page.</summary>
    private void Protect(Action work)
    {
        try
        {
            work();
        }
        catch (Exception exception)
        {
            Report(exception.ToString());
        }
    }
}

/// <summary>The colors and shapes of an application. The browser has the same ones in <c>app.css</c>.</summary>
internal sealed class DesktopApplication(DesktopAppInfo info) : Application
{
    public override void Initialize()
    {
        Name = info.Title;
        var accent = Color.Parse(info.Color);
        Styles.Add(new FluentTheme
        {
            Palettes =
            {
                [ThemeVariant.Light] = new ColorPaletteResources { Accent = accent, RegionColor = Color.Parse("#f5f6f8") },
                [ThemeVariant.Dark] = new ColorPaletteResources { Accent = accent, RegionColor = Color.Parse("#101318") }
            }
        });
        (string Name, string Light, string Dark)[] colors =
        [
            ("VelaPage", "#f5f6f8", "#101318"), ("VelaSurface", "#ffffff", "#191e26"), ("VelaLine", "#d5d9e0", "#303744"),
            ("VelaControl", "#7c8595", "#7d8799"), ("VelaText", "#171b22", "#eceff4"), ("VelaQuiet", "#566072", "#a3adbd"),
            ("VelaDanger", "#b3261e", "#ff8a80"), ("VelaOnDanger", "#ffffff", "#2b0704"),
            ("VelaAccent", info.Color, info.Color), ("VelaOnAccent", info.TextColor, info.TextColor), ("VelaAccentText", info.LightAccent, info.DarkAccent),
            ("TextControlBackground", "#ffffff", "#191e26"), ("TextControlBackgroundPointerOver", "#ffffff", "#191e26"), ("TextControlBackgroundFocused", "#ffffff", "#191e26"),
            ("TextControlBorderBrush", "#7c8595", "#7d8799"), ("ComboBoxBackground", "#ffffff", "#191e26"), ("ComboBoxBorderBrush", "#7c8595", "#7d8799")
        ];
        var (light, dark) = (new ResourceDictionary(), new ResourceDictionary());
        foreach (var color in colors)
        {
            light[color.Name] = new SolidColorBrush(Color.Parse(color.Light));
            dark[color.Name] = new SolidColorBrush(Color.Parse(color.Dark));
        }

        Resources = new ResourceDictionary { ["ControlCornerRadius"] = new CornerRadius(10), ThemeDictionaries = { [ThemeVariant.Light] = light, [ThemeVariant.Dark] = dark } };

        var transparent = Brushes.Transparent;
        Add(static x => x.OfType<Window>(), (TemplatedControl.ForegroundProperty, Resource("VelaText")), (TemplatedControl.FontSizeProperty, 15.0));
        Add(static x => x.OfType<TextBlock>().Class("v-title"), (TextBlock.FontSizeProperty, 26.0), (TextBlock.FontWeightProperty, FontWeight.Bold));
        Add(static x => x.OfType<TextBlock>().Class("v-heading"), (TextBlock.FontSizeProperty, 18.0), (TextBlock.FontWeightProperty, FontWeight.Bold));
        Add(static x => x.OfType<SelectableTextBlock>().Class("v-text"), (TextBlock.LineHeightProperty, 22.0));
        Add(static x => x.OfType<SelectableTextBlock>().Class("v-primary"), (TextBlock.FontWeightProperty, FontWeight.SemiBold));
        Add(static x => x.OfType<SelectableTextBlock>().Class("v-muted"), (TextBlock.ForegroundProperty, Resource("VelaQuiet")), (TextBlock.FontSizeProperty, 14.0));
        Add(static x => x.OfType<SelectableTextBlock>().Class("v-danger"), (TextBlock.ForegroundProperty, Resource("VelaDanger")));
        Add(static x => x.OfType<TextBlock>().Class("v-label"), (TextBlock.ForegroundProperty, Resource("VelaQuiet")), (TextBlock.FontSizeProperty, 13.0));
        Add(static x => x.OfType<Border>().Class("v-card"), (Border.BackgroundProperty, Resource("VelaSurface")), (Border.BorderBrushProperty, Resource("VelaLine")),
            (Border.BorderThicknessProperty, new Thickness(1)), (Border.CornerRadiusProperty, new CornerRadius(14)), (Decorator.PaddingProperty, new Thickness(16)));
        Add(static x => x.OfType<Border>().Class("v-divider"), (Border.BackgroundProperty, Resource("VelaLine")), (Layoutable.HeightProperty, 1.0));
        Add(static x => x.OfType<TextBox>(), (Layoutable.MinHeightProperty, 40.0), (TemplatedControl.PaddingProperty, new Thickness(12, 9)));
        Add(static x => x.OfType<ComboBox>(), (Layoutable.MinHeightProperty, 40.0));
        // The box of the theme is 32 high and starts at the top, so the text needs the same height to be level with it.
        Add(static x => x.OfType<CheckBox>(), (TemplatedControl.CornerRadiusProperty, new CornerRadius(4)), (Layoutable.MinHeightProperty, 32.0),
            (TemplatedControl.PaddingProperty, new Thickness(8, 0, 0, 0)));
        Add(static x => x.OfType<ProgressBar>(), (TemplatedControl.BackgroundProperty, Resource("VelaLine")));
        Add(static x => x.OfType<HyperlinkButton>(), (TemplatedControl.ForegroundProperty, Resource("VelaAccentText")), (TemplatedControl.PaddingProperty, new Thickness(0, 4)));

        Add(static x => x.OfType<Button>().Class("v-button"), (TemplatedControl.BackgroundProperty, Resource("VelaSurface")), (TemplatedControl.ForegroundProperty, Resource("VelaText")),
            (TemplatedControl.BorderBrushProperty, Resource("VelaLine")), (TemplatedControl.BorderThicknessProperty, new Thickness(1)),
            (TemplatedControl.PaddingProperty, new Thickness(16, 8)), (Layoutable.MinHeightProperty, 40.0), (TemplatedControl.FontWeightProperty, FontWeight.Medium));
        Add(static x => x.OfType<Button>().Class("v-danger"), (TemplatedControl.ForegroundProperty, Resource("VelaDanger")));
        Add(static x => x.OfType<Button>().Class("v-primary"), (TemplatedControl.BackgroundProperty, Resource("VelaAccent")), (TemplatedControl.ForegroundProperty, Resource("VelaOnAccent")),
            (TemplatedControl.BorderBrushProperty, transparent));
        Add(static x => x.OfType<Button>().Class("v-danger").Class("v-primary"), (TemplatedControl.BackgroundProperty, Resource("VelaDanger")), (TemplatedControl.ForegroundProperty, Resource("VelaOnDanger")));
        Add(static x => x.OfType<Button>().Class("v-muted"), (TemplatedControl.BackgroundProperty, transparent), (TemplatedControl.ForegroundProperty, Resource("VelaAccentText")),
            (TemplatedControl.BorderBrushProperty, transparent));
        // The theme has its own colors for each state, which do not know the ones above.
        foreach (var (state, opacity) in new[] { (":pointerover", 0.86), (":pressed", 0.72), (":disabled", 0.5) })
        {
            Add(x => x.OfType<Button>().Class("v-button").Class(state).Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"),
                (ContentPresenter.BackgroundProperty, new TemplateBinding(TemplatedControl.BackgroundProperty)),
                (ContentPresenter.ForegroundProperty, new TemplateBinding(TemplatedControl.ForegroundProperty)),
                (ContentPresenter.BorderBrushProperty, new TemplateBinding(TemplatedControl.BorderBrushProperty)),
                (Visual.OpacityProperty, opacity));
        }

        static DynamicResourceExtension Resource(string name) => new(name);

        void Add(Func<Selector?, Selector> selector, params ReadOnlySpan<(AvaloniaProperty Property, object Value)> setters)
        {
            var style = new Style(selector);
            foreach (var (property, value) in setters)
            {
                style.Setters.Add(new Setter(property, value));
            }

            Styles.Add(style);
        }
    }
}
