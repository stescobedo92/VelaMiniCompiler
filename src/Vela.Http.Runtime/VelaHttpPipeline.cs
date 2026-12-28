using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Vela.Runtime;
using IPNetwork = System.Net.IPNetwork;

namespace Vela.Http;

public sealed partial class HttpServer
{
    private sealed record BearerSettings(string Issuer, string Audience, JwtKeys Keys);

    /// <summary>How many requests one client can send to a path, or to the complete server when the path is null.</summary>
    private sealed record RequestLimit(string? Path, int Count, int Seconds);

    private BearerSettings? _bearer;
    private string? _origin;
    private (string Certificate, string Password)? _tls;
    private readonly List<RequestLimit> _limits = [];
    private readonly List<IPNetwork> _proxies = [];
    private bool _protectBrowsers;
    private readonly List<Func<VelaHttpRequest, ValueTask<Option<VelaHttpDetailedResponse>>>> _filters = [];
    private readonly Dictionary<string, Func<string, string>> _sockets = new(StringComparer.OrdinalIgnoreCase);
    private Func<bool>? _ready;
    private bool _logging;

    /// <summary>Initialize a statically generated controller once without runtime discovery.</summary>
    public void Controller<T>(T instance, Action<HttpServer, T> register)
    {
        BeforeStart();
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(register);
        register(this, instance);
    }

    private void BeforeStart()
    {
        if (_app is not null)
        {
            throw Mistake("Configure the HTTP server before starting it.");
        }
    }

    /// <summary>Require a signed HS256 bearer token on every endpoint, including the fallback route.</summary>
    public void UseJwt(string issuer, string audience, string secret)
    {
        BeforeStart();
        RequireText(issuer, "issuer of the tokens");
        RequireText(audience, "audience of the tokens");
        _bearer = new(issuer, audience, ReadKeys(() => new JwtKeys(secret)));
    }

    /// <summary>
    /// Requires a token like <see cref="UseJwt"/>, with keys that can change while the server runs. The first key signs the
    /// tokens of <see cref="IssueToken"/>, and all of them check the tokens that arrive.
    /// </summary>
    /// <param name="issuer">Who gives the tokens.</param>
    /// <param name="audience">Who they are for.</param>
    /// <param name="read">Returns one <c>id:secret</c> on each line. The server calls it now, and then at most every ten seconds.</param>
    public void UseJwtKeys(string issuer, string audience, Func<string> read) => UseKeys(issuer, audience, read, arePublic: false);

    /// <summary>
    /// Requires a token that another program signed with RS256 or ES256. This server only has the public keys, so it checks
    /// tokens and cannot give them.
    /// </summary>
    /// <param name="issuer">Who gives the tokens.</param>
    /// <param name="audience">Who they are for.</param>
    /// <param name="read">Returns one <c>id:algorithm:key</c> on each line. The server calls it as the one of <see cref="UseJwtKeys"/>.</param>
    public void UseJwtPublicKeys(string issuer, string audience, Func<string> read) => UseKeys(issuer, audience, read, arePublic: true);

    private void UseKeys(string issuer, string audience, Func<string> read, bool arePublic)
    {
        BeforeStart();
        RequireText(issuer, "issuer of the tokens");
        RequireText(audience, "audience of the tokens");
        ArgumentNullException.ThrowIfNull(read);
        _bearer = new(issuer, audience, ReadKeys(() => new JwtKeys(read, ReportProblem, Clock, arePublic)));
    }

    private JwtKeys ReadKeys(Func<JwtKeys> create)
    {
        try
        {
            return create();
        }
        catch (ArgumentException error)
        {
            throw Mistake(VelaFailure.Explain(error), error);
        }
    }

    /// <summary>Gets the clock of the keys. Tests replace it.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>Writes a token that this server accepts.</summary>
    /// <param name="subject">The user, which a request returns as its subject.</param>
    /// <param name="roles">The roles of the user.</param>
    /// <param name="minutes">How long the token is valid. Nothing can end it earlier except the removal of its key.</param>
    /// <param name="claims">Other data for the policies, such as the company of the user. Everybody who has the token can read it.</param>
    /// <param name="sourceLocation">The Vela source location. Several requests can call this at the same time, so it is not the one of <see cref="At"/>.</param>
    public string IssueToken(string subject, VelaVector<string> roles, int minutes, VelaHashMap<string, string>? claims = null, string? sourceLocation = null)
    {
        const int MaximumMinutes = 60 * 24 * 30;
        VelaNetworkFailure.RequireText(subject, "subject of the token", sourceLocation);
        ArgumentNullException.ThrowIfNull(roles);
        if (minutes is < 1 or > MaximumMinutes)
        {
            throw new VelaNetworkException($"A token is valid from 1 to {MaximumMinutes} minutes, but received {minutes}.", sourceLocation);
        }

        var (issuer, audience, keys) = _bearer
            ?? throw new VelaNetworkException("Configure the JWT keys of the server before it gives tokens.", sourceLocation);
        if (keys.ArePublic)
        {
            throw new VelaNetworkException("The server only has public keys, which check tokens and cannot sign them. The program with the private key gives the tokens.", sourceLocation);
        }

        var signing = keys.Signing ?? throw new VelaNetworkException("The server has no JWT keys, so it cannot give tokens.", sourceLocation);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            foreach (var (name, value) in claims ?? [])
            {
                if (name is "iss" or "aud" or "sub" or "iat" or "nbf" or "exp" or "jti" or "role")
                {
                    throw new VelaNetworkException($"The server writes the claim '{name}', so it cannot be replaced.", sourceLocation);
                }

                json.WriteString(name, value);
            }

            json.WriteString("iss", issuer);
            json.WriteString("aud", audience);
            json.WriteString("sub", subject);
            json.WriteNumber("iat", now);
            json.WriteNumber("nbf", now);
            json.WriteNumber("exp", now + (minutes * 60L));
            json.WriteStartArray("role");
            foreach (var role in roles)
            {
                json.WriteStringValue(role);
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Tokens.CreateToken(Encoding.UTF8.GetString(buffer.WrittenSpan), new SigningCredentials(signing, SecurityAlgorithms.HmacSha256));
    }

    private static readonly JsonWebTokenHandler Tokens = new() { SetDefaultTimesOnTokenCreation = false };

    /// <summary>Records a problem that no request can report.</summary>
    private void ReportProblem(string message)
    {
        if (_logging && _app is { } app)
        {
            LogProblem(app.Logger, message, null);
        }
        else
        {
            (Errors ?? Console.Error).WriteLine(message);
        }
    }

    /// <summary>Gets where the server writes a problem when it has no log. Tests replace it.</summary>
    internal TextWriter? Errors { get; init; }

    // The route of a request that only receives texts. The others have it in their endpoint.
    private static readonly object RouteItem = new();

    /// <summary>
    /// Gets the route as the program wrote it. The path that arrived can have personal data, or line breaks that forge
    /// a line of the log.
    /// </summary>
    private static string DescribeRoute(HttpContext context) => context.Items.TryGetValue(RouteItem, out var item) && item is string path ? path
        : context.GetEndpoint() is RouteEndpoint { RoutePattern.RawText: { } route } && route != "/{**path}" ? route
        : "(no route)";

    /// <summary>Records why a request failed. Its client only learns that it did, because the reason can have private data.</summary>
    private void ReportFailure(HttpContext context, Exception failure)
    {
        var reason = VelaFailure.Describe(failure).ReplaceLineEndings(" ");
        var trace = Environment.GetEnvironmentVariable(VelaFailure.BacktraceVariable) == "1" ? failure : null;
        if (_logging && _app is { } app)
        {
            LogFailure(app.Logger, context.Request.Method, DescribeRoute(context), reason, trace);
            return;
        }

        var line = $"error: {context.Request.Method} {DescribeRoute(context)}: {reason}";
        (Errors ?? Console.Error).WriteLine(trace is null ? line : line + Environment.NewLine + trace);
    }

    /// <summary>Allow one exact browser origin for CORS and WebSocket upgrades.</summary>
    public void AllowOrigin(string origin)
    {
        BeforeStart();
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")
            || uri.UserInfo.Length != 0 || uri.GetLeftPart(UriPartial.Authority) != origin)
        {
            throw Mistake("Provide an exact HTTP(S) origin without a trailing slash.");
        }

        _origin = origin;
    }

    /// <summary>
    /// Limits the requests of each client in a fixed window of time. A client is an IPv4 address or an IPv6 network of 64 bits.
    /// A request counts in every limit that includes its path.
    /// </summary>
    /// <param name="count">The requests that each client can send.</param>
    /// <param name="seconds">The length of the window.</param>
    /// <param name="path">Limits only this path and the ones below it. A later call with the same path replaces the limit.</param>
    public void LimitRequests(int count, int seconds, string? path = null)
    {
        BeforeStart();
        if (count <= 0 || seconds <= 0)
        {
            throw Mistake("A limit needs a positive number of requests and of seconds.");
        }

        if (path is not null && (path is not ['/', _, ..] || path.EndsWith('/') || path.IndexOfAny(['{', '}', '?', '#', '%']) != -1))
        {
            throw Mistake("The path of a limit starts with '/', does not end with it and has no variables, such as /api/login.");
        }

        _limits.RemoveAll(limit => string.Equals(limit.Path, path, StringComparison.OrdinalIgnoreCase));
        _limits.Add(new(path, count, seconds));
    }

    /// <summary>
    /// Reads the address and the protocol of the client from the <c>X-Forwarded</c> headers when a request arrives from this
    /// proxy. Any other sender could write them, so without this call the server ignores them. Each call accepts one more proxy
    /// in the way of a request.
    /// </summary>
    /// <param name="address">The address of the proxy, or its network such as <c>10.0.0.0/8</c>.</param>
    public void TrustProxy(string address)
    {
        BeforeStart();
        if (IPAddress.TryParse(address, out var single))
        {
            _proxies.Add(new(single, single.AddressFamily == AddressFamily.InterNetwork ? 32 : 128));
            return;
        }

        // A prefix of zero bits is everybody, and then any client could choose its address.
        if (!IPNetwork.TryParse(address, out var network) || network.PrefixLength == 0)
        {
            throw Mistake("A trusted proxy is an IP address or a network, such as 10.0.0.1 or 10.0.0.0/8.");
        }

        _proxies.Add(network);
    }

    /// <summary>
    /// Adds the headers that protect a browser to each answer that does not choose them: nothing can load or show the answer as
    /// a page, it sends no address to other sites, and a server with HTTPS is only used with HTTPS during one year.
    /// </summary>
    public void UseSecurityHeaders()
    {
        BeforeStart();
        _protectBrowsers = true;
    }

    /// <summary>Serve the listener exclusively over TLS with a PKCS#12 certificate.</summary>
    public void UseTls(string certificate, string password)
    {
        BeforeStart();
        RequireText(certificate, "path of the certificate");
        _tls = (Path.GetFullPath(certificate), password);
    }

    /// <summary>Enable structured request logs without bodies, query strings or headers.</summary>
    public void UseLogging()
    {
        BeforeStart();
        _logging = true;
    }

    /// <summary>Expose separate liveness and readiness endpoints.</summary>
    public void Health(Func<bool> ready)
    {
        BeforeStart();
        ArgumentNullException.ThrowIfNull(ready);
        _ready = ready;
    }

    /// <summary>Register an ordered request filter. None continues to the next handler.</summary>
    public void Middleware(Func<VelaHttpRequest, Option<VelaHttpDetailedResponse>> filter)
    {
        BeforeStart();
        ArgumentNullException.ThrowIfNull(filter);
        _filters.Add(request => ValueTask.FromResult(filter(request)));
    }

    /// <summary>Await an ordered request filter without blocking the server thread.</summary>
    public void MiddlewareAsync(Func<VelaHttpRequest, Task<Option<VelaHttpDetailedResponse>>> filter)
    {
        BeforeStart();
        ArgumentNullException.ThrowIfNull(filter);
        _filters.Add(request => new ValueTask<Option<VelaHttpDetailedResponse>>(filter(request)));
    }

    /// <summary>Map a bounded UTF-8 text message handler.</summary>
    public void WebSocket(string path, Func<string, string> handler)
    {
        BeforeStart();
        ArgumentNullException.ThrowIfNull(handler);
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith('/') || path.IndexOfAny(['{', '}', '?', '#']) != -1)
        {
            throw Mistake("Expected a literal WebSocket path.");
        }

        if (!_sockets.TryAdd(path, handler))
        {
            throw Mistake($"The WebSocket path '{path}' is already registered.");
        }
    }

    private void ConfigureServices(WebApplicationBuilder builder)
    {
        if (_logging)
        {
            builder.Logging.AddJsonConsole().AddFilter("Microsoft", LogLevel.Warning);
        }

        if (_origin is { } origin)
        {
            builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
                policy.WithOrigins(origin).WithMethods("GET", "POST", "PUT", "DELETE", "PATCH")
                    .WithHeaders("Authorization", "Content-Type")));
        }

        if (_limits.Count > 0)
        {
            // The limits of a path go first, so a request that they refuse does not count for the complete server.
            PartitionedRateLimiter<HttpContext>[] limiters = [.. _limits.OrderBy(static limit => limit.Path is null).Select(CreateLimiter)];
            builder.Services.AddRateLimiter(options =>
            {
                options.GlobalLimiter = limiters is [var only] ? only : PartitionedRateLimiter.CreateChained(limiters);
                options.OnRejected = (rejected, _) => new ValueTask(RefuseAsync(rejected));
            });
        }

        if (_bearer is { } jwt)
        {
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.IncludeErrorDetails = false;
                options.SaveToken = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    RequireSignedTokens = true, ValidateIssuerSigningKey = true,
                    IssuerSigningKeyResolver = (_, _, id, _) => jwt.Keys.Find(id),
                    AlgorithmValidator = static (algorithm, key, token, _) => JwtKeys.Accepts(algorithm, key, token),
                    ValidateIssuer = true, ValidIssuer = jwt.Issuer,
                    ValidateAudience = true, ValidAudience = jwt.Audience, IgnoreTrailingSlashWhenValidatingAudience = false,
                    RequireExpirationTime = true, ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(15),
                    NameClaimType = "sub", RoleClaimType = "role"
                };
            });
            builder.Services.AddAuthorization(options =>
                options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        }
    }

    private static PartitionedRateLimiter<HttpContext> CreateLimiter(RequestLimit limit)
    {
        var settings = new FixedWindowRateLimiterOptions { PermitLimit = limit.Count, Window = TimeSpan.FromSeconds(limit.Seconds), QueueLimit = 0 };
        return PartitionedRateLimiter.Create<HttpContext, ulong>(context =>
            limit.Path is null || context.Request.Path.StartsWithSegments(limit.Path)
                ? RateLimitPartition.GetFixedWindowLimiter(ClientOf(context), _ => settings)
                : RateLimitPartition.GetNoLimiter(0UL));
    }

    /// <summary>Gets what counts as one client: an IPv4 address, or the network of 64 bits that a subscriber of IPv6 controls.</summary>
    private static ulong ClientOf(HttpContext context)
    {
        if (context.Connection.RemoteIpAddress is not { } address)
        {
            return 0;
        }

        address = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        return address.AddressFamily == AddressFamily.InterNetwork ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt64BigEndian(bytes);
    }

    private Task RefuseAsync(OnRejectedContext rejected)
    {
        var wait = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var time) ? (long)Math.Ceiling(time.TotalSeconds) : 1;
        return RejectAsync(rejected.HttpContext, StatusCodes.Status429TooManyRequests, "{\"error\":\"too_many_requests\"}", Math.Max(wait, 1));
    }

    private static readonly Action<ILogger, string, string, int, long, Exception?> LogResponse =
        LoggerMessage.Define<string, string, int, long>(LogLevel.Information, new EventId(1, "Request"), "{Method} {Route} returned {StatusCode} in {Milliseconds} ms");

    private static readonly Action<ILogger, string, string, string, Exception?> LogFailure =
        LoggerMessage.Define<string, string, string>(LogLevel.Error, new EventId(3, "Failure"), "{Method} {Route} failed: {Reason}");

    private static readonly Action<ILogger, string, Exception?> LogProblem =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(2, "Problem"), "{Problem}");

    private void ConfigurePipeline(WebApplication app)
    {
        if (_proxies.Count > 0)
        {
            var forwarded = new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
                ForwardLimit = _proxies.Count
            };
            forwarded.KnownProxies.Clear();
            forwarded.KnownIPNetworks.Clear();
            foreach (var network in _proxies)
            {
                forwarded.KnownIPNetworks.Add(network);
            }

            app.UseForwardedHeaders(forwarded);
        }

        app.Use(async (context, next) =>
        {
            var start = _logging ? Stopwatch.GetTimestamp() : 0;
            Protect(context);
            try
            {
                await next(context);
            }
            // Two clauses and not a filter with a variable, which every request would keep in its state.
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                context.Abort();
            }
            catch (VelaCancellationException) when (context.RequestAborted.IsCancellationRequested)
            {
                context.Abort();
            }
            catch (Exception error) when (error is WebSocketException or ConnectionResetException)
            {
                // The client left without saying goodbye.
                context.Abort();
            }
            catch (BadHttpRequestException error)
            {
                await RejectAsync(context, error.StatusCode, "{\"error\":\"bad_request\"}");
            }
            catch (Exception error)
            {
                ReportFailure(context, error);
                await RejectAsync(context, StatusCodes.Status500InternalServerError, "{\"error\":\"internal_error\"}");
            }
            finally
            {
                if (_logging)
                {
                    LogResponse(app.Logger, context.Request.Method, DescribeRoute(context), context.Response.StatusCode, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds, null);
                }
            }
        });
        app.UseRouting();
        if (_origin is not null)
        {
            app.UseCors();
        }

        if (_limits.Count > 0)
        {
            app.UseRateLimiter();
        }

        if (_bearer is not null)
        {
            app.UseAuthentication();
            app.UseAuthorization();
        }

        if (_ready is { } ready)
        {
            // A load balancer has no token, and the answers have no data.
            app.MapGet("/health/live", (HttpContext context) => Results.NoContent().ExecuteAsync(context)).AllowAnonymous();
            app.MapGet("/health/ready", (HttpContext context) => Results.StatusCode(ready() ? 204 : 503).ExecuteAsync(context)).AllowAnonymous();
        }

        if (_sockets.Count > 0)
        {
            var options = new WebSocketOptions();
            if (_origin is not null)
            {
                options.AllowedOrigins.Add(_origin);
            }

            app.UseWebSockets(options);
            foreach (var (path, handler) in _sockets)
            {
                app.MapGet(path, Filtered(context => ServeSocket(context, handler)));
            }
        }
    }

    /// <summary>Writes the headers that protect a browser. The route runs later, so it can replace them.</summary>
    private void Protect(HttpContext context)
    {
        var headers = context.Response.Headers;

        // Without it a browser can guess the type of the answer, and a text of a user can become a page with scripts.
        headers.XContentTypeOptions = "nosniff";
        if (!_protectBrowsers)
        {
            return;
        }

        headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
        headers["Referrer-Policy"] = "no-referrer";
        if (context.Request.IsHttps)
        {
            headers.StrictTransportSecurity = "max-age=31536000";
        }
    }

    private async Task RejectAsync(HttpContext context, int status, string body, long retryAfter = 0)
    {
        if (context.Response.HasStarted)
        {
            context.Abort();
            return;
        }

        context.Response.Clear();
        Protect(context);
        if (retryAfter > 0)
        {
            context.Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
        }

        await Write(context.Response, status, body);
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private async Task ServeSocket(HttpContext context, Func<string, string> handler)
    {
        if (!context.WebSockets.IsWebSocketRequest || (_origin is null && context.Request.Headers.ContainsKey("Origin")))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var cancellation = context.RequestAborted;
        var buffer = new byte[Math.Min(_maxBodyBytes, 8192)];
        using var message = new MemoryStream();
        while (socket.State == WebSocketState.Open)
        {
            var frame = await socket.ReceiveAsync(buffer.AsMemory(), cancellation);
            if (frame.MessageType != WebSocketMessageType.Text || message.Length + frame.Count > _maxBodyBytes)
            {
                var code = frame.MessageType switch
                {
                    WebSocketMessageType.Close => WebSocketCloseStatus.NormalClosure,
                    WebSocketMessageType.Binary => WebSocketCloseStatus.InvalidMessageType,
                    _ => WebSocketCloseStatus.MessageTooBig
                };
                await socket.CloseOutputAsync(code, null, cancellation);
                return;
            }

            message.Write(buffer, 0, frame.Count);
            if (frame.EndOfMessage)
            {
                var text = StrictUtf8.GetString(message.GetBuffer(), 0, (int)message.Length);
                message.SetLength(0);
                var reply = handler(text);
                if (StrictUtf8.GetByteCount(reply) > _maxBodyBytes)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.MessageTooBig, null, cancellation);
                    return;
                }

                var response = StrictUtf8.GetBytes(reply);
                await socket.SendAsync(response.AsMemory(), WebSocketMessageType.Text, true, cancellation);
            }
        }
    }
}
