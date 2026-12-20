using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Vela.Runtime;

namespace Vela.Http;

public sealed partial class HttpServer
{
    private sealed record BearerSettings(string Issuer, string Audience, SymmetricSecurityKey Key);
    private BearerSettings? _bearer;
    private string? _origin;
    private (string Certificate, string Password)? _tls;
    private (int Limit, int Seconds)? _window;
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
            throw new InvalidOperationException("Configure the HTTP server before starting it.");
        }
    }

    /// <summary>Require a signed HS256 bearer token on every endpoint, including the fallback route.</summary>
    public void UseJwt(string issuer, string audience, string secret)
    {
        BeforeStart();
        ArgumentException.ThrowIfNullOrWhiteSpace(issuer);
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        var key = Encoding.UTF8.GetBytes(secret);
        if (key.Length < 32)
        {
            throw new ArgumentException("Use a random signing secret of at least 32 bytes.", nameof(secret));
        }

        _bearer = new(issuer, audience, new SymmetricSecurityKey(key));
    }

    /// <summary>Allow one exact browser origin for CORS and WebSocket upgrades.</summary>
    public void AllowOrigin(string origin)
    {
        BeforeStart();
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")
            || uri.UserInfo.Length != 0 || uri.GetLeftPart(UriPartial.Authority) != origin)
        {
            throw new ArgumentException("Provide an exact HTTP(S) origin without a trailing slash.", nameof(origin));
        }

        _origin = origin;
    }

    /// <summary>Limit requests per remote IP in each fixed time window.</summary>
    public void LimitRequests(int count, int seconds)
    {
        BeforeStart();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        _window = (count, seconds);
    }

    /// <summary>Serve the listener exclusively over TLS with a PKCS#12 certificate.</summary>
    public void UseTls(string certificate, string password)
    {
        BeforeStart();
        ArgumentException.ThrowIfNullOrWhiteSpace(certificate);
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
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!path.StartsWith('/') || path.IndexOfAny(['{', '}', '?', '#']) != -1)
        {
            throw new ArgumentException("Expected a literal WebSocket path.", nameof(path));
        }

        _sockets.Add(path, handler);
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

        if (_window is { } window)
        {
            builder.Services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, IPAddress>(context =>
                    RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress ?? IPAddress.None,
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = window.Limit, Window = TimeSpan.FromSeconds(window.Seconds), QueueLimit = 0
                        }));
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
                    RequireSignedTokens = true, ValidateIssuerSigningKey = true, IssuerSigningKey = jwt.Key,
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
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

    private static readonly Action<ILogger, string, int, Exception?> LogResponse =
        LoggerMessage.Define<string, int>(LogLevel.Information, new EventId(1, "Request"), "{Method} returned {StatusCode}");

    private void ConfigurePipeline(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                context.Abort();
            }
            catch (Exception)
            {
                if (context.Response.HasStarted)
                {
                    context.Abort();
                    return;
                }

                context.Response.Clear();
                context.Response.StatusCode = 500;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync("{\"error\":\"internal_error\"}", context.RequestAborted);
            }
            finally
            {
                if (_logging)
                {
                    LogResponse(app.Logger, context.Request.Method, context.Response.StatusCode, null);
                }
            }
        });
        app.UseRouting();
        if (_origin is not null)
        {
            app.UseCors();
        }

        if (_window.HasValue)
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
            app.MapGet("/health/live", (HttpContext context) => Results.NoContent().ExecuteAsync(context));
            app.MapGet("/health/ready", (HttpContext context) => Results.StatusCode(ready() ? 204 : 503).ExecuteAsync(context));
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
                app.MapGet(path, (HttpContext context) => ServeSocket(context, handler));
            }
        }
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
