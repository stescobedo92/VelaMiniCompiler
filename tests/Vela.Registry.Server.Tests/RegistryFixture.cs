using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vela.Packages;
using Vela.Packages.Tuf;
using Xunit;

namespace Vela.Registry.Server.Tests;

/// <summary>A registry on a loopback port with its own keys, database and clock.</summary>
internal sealed class RegistryFixture : IAsyncDisposable
{
    public const string Password = "correct-horse-battery";

    private const int FirstPort = 20_000;
    private const int PortCount = 10_000;

    private static int _nextPort = Random.Shared.Next(PortCount);

    private readonly Dictionary<string, string?> _settings;
    private WebApplication _app;

    private RegistryFixture(string root, Uri address, Dictionary<string, string?> settings, TestClock clock)
    {
        Root = root;
        Address = address;
        _settings = settings;
        Clock = clock;
        _app = null!;
        Client = new HttpClient(CreateHandler()) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(30) };
    }

    public string Root { get; }

    public Uri Address { get; }

    public TestClock Clock { get; }

    public HttpClient Client { get; }

    public List<string> Log { get; } = [];

    public IServiceProvider Services => _app.Services;

    public string DataPath => Path.Combine(Root, "data");

    public string KeysPath => Path.Combine(Root, "trust", "keys");

    public string UploadsPath => Path.Combine(DataPath, "uploads");

    public static async Task<RegistryFixture> CreateAsync(params (string Key, string? Value)[] settings)
    {
        var root = Directory.CreateTempSubdirectory("vela-registry-").FullName;
        var address = new Uri($"http://127.0.0.1:{FindPort()}/");
        var clock = new TestClock();
        RegistryTrustCommands.Initialize(Path.Combine(root, "trust"), clock, TextWriter.Null);
        var values = new Dictionary<string, string?>
        {
            ["Registry:PublicUrl"] = address.ToString(),
            ["Registry:DataPath"] = Path.Combine(root, "data"),
            ["Registry:KeysPath"] = Path.Combine(root, "trust", "keys"),
            ["Registry:Registration"] = "open",
            ["Registry:AuthRequestsPerMinute"] = "10000",
            ["Registry:WriteRequestsPerMinute"] = "10000",
            ["Registry:ReadRequestsPerMinute"] = "100000",
            ["Registry:MaxUploadsPerClient"] = "4"
        };
        foreach (var (key, value) in settings)
        {
            values[key.Contains(':', StringComparison.Ordinal) ? key : "Registry:" + key] = value;
        }

        var fixture = new RegistryFixture(root, address, values, clock);
        await fixture.StartAsync();
        return fixture;
    }

    /// <summary>Creates a handler that opens a connection for each request, because a test can restart the server between two of them.</summary>
    internal static SocketsHttpHandler CreateHandler() => new() { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.Zero };

    /// <summary>
    /// Finds a free port for a server that must know its address before it starts. The port is below the ones that the
    /// system gives to outgoing connections. Another test could take one of those before the server starts, or while it restarts.
    /// </summary>
    private static int FindPort()
    {
        for (var attempt = 0; attempt < PortCount; attempt++)
        {
            var port = FirstPort + (int)((uint)Interlocked.Increment(ref _nextPort) % PortCount);
            using var probe = new TcpListener(IPAddress.Loopback, port);
            try
            {
                probe.Start();
                return port;
            }
            catch (SocketException)
            {
                // Another program uses this port, or Windows reserves it.
            }
        }

        throw new InvalidOperationException($"No port from {FirstPort} to {FirstPort + PortCount - 1} is free.");
    }

    public async Task StartAsync()
    {
        _app = RegistryApplication.Build([], builder =>
        {
            builder.WebHost.UseUrls(Address.ToString());
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(new ListLogger(Log));
            builder.Configuration.AddInMemoryCollection(_settings);
            builder.Services.AddSingleton<TimeProvider>(Clock);
        });
        await _app.StartAsync();
    }

    public async Task StopAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    public async Task RestartAsync(params (string Key, string? Value)[] settings)
    {
        await StopAsync();
        foreach (var (key, value) in settings)
        {
            _settings["Registry:" + key] = value;
        }

        await StartAsync();
    }

    /// <summary>Starts a stopped registry after changing one setting.</summary>
    public Task StartWithAsync(string key, string? value)
    {
        _settings["Registry:" + key] = value;
        return StartAsync();
    }

    /// <summary>Creates the services of an administration command: another process on the same data.</summary>
    public ServiceProvider CreateCommandServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(Clock);
        RegistryApplication.AddServices(services, Services.GetRequiredService<RegistrySettings>());
        return services.BuildServiceProvider();
    }

    /// <summary>Runs an administration command while the server runs, and returns what it prints.</summary>
    public async Task<string> CommandAsync(string command, params string[] args)
    {
        var output = new StringWriter();
        await using var services = CreateCommandServices();
        Assert.True(await ModerationCommands.RunAsync(services, command, args, output));
        return output.ToString();
    }

    /// <summary>Opens a browser: cookies are kept, and writes carry the origin and header of the site.</summary>
    public Browser OpenBrowser() => new(Address);

    public async Task<Browser> SignUpAsync(string handle)
    {
        var browser = OpenBrowser();
        using var response = await browser.PostAsync("api/v1/auth/register", new { handle, email = handle + "@example.test", password = Password });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return browser;
    }

    public async Task<Browser> SignInAdminAsync(string handle = "operator")
    {
        await Services.GetRequiredService<AccountService>().CreateAsync(handle, handle + "@example.test", Password, isAdmin: true, CancellationToken.None);
        var browser = OpenBrowser();
        using var response = await browser.PostAsync("api/v1/auth/login", new { login = handle, password = Password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return browser;
    }

    /// <summary>
    /// Authenticates a browser as the server does when a request begins, so that a test can change something before the request ends.
    /// </summary>
    public Task<Caller> AuthenticateAsync(Browser browser)
    {
        var context = new DefaultHttpContext { Request = { Method = HttpMethods.Get } };
        context.Request.Headers.Cookie = browser.Cookies.GetCookieHeader(Address);
        return Services.GetRequiredService<RequestGuard>().RequireSessionAsync(context);
    }

    /// <summary>Uploads as the CLI does.</summary>
    public async Task<HttpResponseMessage> PushAsync(byte[] archive, string? key, string field = "package")
    {
        using var content = new MultipartFormDataContent { { new ByteArrayContent(archive), field, "package.vpkg" } };
        using var request = new HttpRequestMessage(HttpMethod.Put, "api/v2/package") { Content = content };
        if (key is not null)
        {
            request.Headers.Add("X-Vela-ApiKey", key);
        }

        return await Client.SendAsync(request);
    }

    public async Task PublishAsync(string key, string name, string version = "1.0.0", string manifest = "", string dependencies = "")
    {
        using var response = await PushAsync(TestArchive.Create(name, version, manifest, dependencies), key);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
    }

    public async Task<JsonElement> GetJsonAsync(string path)
    {
        using var response = await Client.GetAsync(new Uri(path, UriKind.Relative));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{path}: {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    /// <summary>Downloads the metadata and checks it with the code clients use.</summary>
    public async Task<IReadOnlyDictionary<string, TufTargetFile>> VerifiedTargetsAsync() => TufVerifier.VerifyTargets(
        await Client.GetStringAsync(new Uri("v3/tuf/root.json", UriKind.Relative)),
        await Client.GetStringAsync(new Uri("v3/tuf/targets.json", UriKind.Relative)));

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await StopAsync();
        Directory.Delete(Root, recursive: true);
    }

    internal static async Task AssertProblemAsync(HttpStatusCode status, string code, HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(status == response.StatusCode, $"expected {(int)status} {code}, received {(int)response.StatusCode} {text}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(code, JsonDocument.Parse(text).RootElement.GetProperty("code").GetString());
        response.Dispose();
    }

    private sealed class ListLogger(List<string> lines) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (lines)
            {
                lines.Add($"{logLevel}: {formatter(state, exception)} {exception}");
            }
        }

        public void Dispose()
        {
        }
    }
}

internal sealed class TestClock : TimeProvider
{
    private long _offsetTicks;

    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddTicks(Volatile.Read(ref _offsetTicks));

    public void Advance(TimeSpan time) => Interlocked.Add(ref _offsetTicks, time.Ticks);
}

internal sealed class Browser : IDisposable
{
    private readonly SocketsHttpHandler _handler = RegistryFixture.CreateHandler();
    private readonly HttpClient _client;

    public Browser(Uri address)
    {
        _client = new HttpClient(_handler) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(30) };
        Origin = address.GetLeftPart(UriPartial.Authority);
    }

    public string? Origin { get; set; }

    public string? RequestHeader { get; set; } = "1";

    public CookieContainer Cookies => _handler.CookieContainer;

    public Task<HttpResponseMessage> GetAsync(string path) => SendAsync(HttpMethod.Get, path, null);

    public Task<HttpResponseMessage> PostAsync(string path, object? body = null) => SendAsync(HttpMethod.Post, path, JsonContent.Create(body));

    public Task<HttpResponseMessage> PutAsync(string path, object? body) => SendAsync(HttpMethod.Put, path, JsonContent.Create(body));

    public Task<HttpResponseMessage> DeleteAsync(string path) => SendAsync(HttpMethod.Delete, path, null);

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (method != HttpMethod.Get)
        {
            if (Origin is not null)
            {
                request.Headers.Add("Origin", Origin);
            }

            if (RequestHeader is not null)
            {
                request.Headers.Add("X-Vela-Request", RequestHeader);
            }
        }

        return await _client.SendAsync(request);
    }

    public async Task<JsonElement> GetJsonAsync(string path) => await ReadAsync(await GetAsync(path));

    public async Task<JsonElement> PostJsonAsync(string path, object? body = null) => await ReadAsync(await PostAsync(path, body));

    public static async Task SucceedAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    public async Task<string> CreateKeyAsync(string pattern = "*", int days = 30, params string[] scopes)
    {
        var key = await PostJsonAsync(
            "api/v1/account/api-keys", new { name = "test", scopes = scopes.Length == 0 ? ["push-new", "push-version", "unlist"] : scopes, pattern, expiresInDays = days });
        return key.GetProperty("secret").GetString()!;
    }

    public void Dispose()
    {
        _client.Dispose();
        _handler.Dispose();
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
            return JsonDocument.Parse(text).RootElement;
        }
    }
}

/// <summary>Builds archives in memory in the format of <c>vela package pack</c>.</summary>
internal static class TestArchive
{
    public static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    public static byte[] Create(
        string name = "acme.demo", string version = "1.0.0", string manifest = "", string dependencies = "", bool withFileList = true,
        string source = "fn demo_value() -> Int { return 7; }", params (string Path, byte[] Content)[] files)
    {
        var entries = new List<(string Path, byte[] Content)>
        {
            ("vela.toml", Encoding.UTF8.GetBytes(
                $"[package]\nname = \"{name}\"\nversion = \"{version}\"\nkind = \"source-library\"\n{manifest}\n[dependencies]\n{dependencies}\n")),
            ("src/lib.vela", Encoding.UTF8.GetBytes(source))
        };
        entries.AddRange(files);
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                Write(zip, path, content);
            }

            if (withFileList)
            {
                Write(zip, "vpkg.json", JsonSerializer.SerializeToUtf8Bytes(new
                {
                    formatVersion = 1,
                    name,
                    version,
                    kind = "source-library",
                    files = entries.Select(static entry => new { path = entry.Path, sha256 = Convert.ToHexStringLower(SHA256.HashData(entry.Content)) })
                }));
            }
        }

        return output.ToArray();
    }

    private static void Write(ZipArchive archive, string name, byte[] content)
    {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(content);
    }

    public static string Target(string name, string version) => string.Create(CultureInfo.InvariantCulture, $"{name}/{version}/package{VelaDependencyArchive.Extension}");
}
