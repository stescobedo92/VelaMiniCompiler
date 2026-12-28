using System.Globalization;
using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Console;
using MinDataRate = Microsoft.AspNetCore.Server.Kestrel.Core.MinDataRate;

namespace Vela.Registry.Server;

/// <summary>Builds the registry host.</summary>
public static class RegistryApplication
{
    /// <summary>For answers that are data: a browser that opens one directly loads, runs and embeds nothing.</summary>
    internal const string ContentPolicy = "default-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    private const string LogTimeFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";

    // Everything but a package upload is small JSON.
    private const int MaxJsonBodyBytes = 64 * 1024;

    /// <summary>Builds the host, optionally configuring its builder before services are registered.</summary>
    /// <param name="args">Host arguments.</param>
    /// <param name="configure">Changes to the builder, for tests and administration commands.</param>
    /// <exception cref="InvalidOperationException">The configuration or the signing keys are not usable.</exception>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        // The slim builder chooses the text format after it reads the configuration, so the format of the operator is read again.
        builder.Services.Configure<ConsoleLoggerOptions>(builder.Configuration.GetSection("Logging:Console"));
        builder.Services.PostConfigure<SimpleConsoleFormatterOptions>(static options => AddTime(options, LogTimeFormat + " "));
        builder.Services.PostConfigure<JsonConsoleFormatterOptions>(static options => AddTime(options, LogTimeFormat));
        configure?.Invoke(builder);
        var settings = RegistrySettings.FromConfiguration(builder.Configuration);
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = MaxJsonBodyBytes;
            options.Limits.MinRequestBodyDataRate = new MinDataRate(settings.MinUploadBytesPerSecond, gracePeriod: TimeSpan.FromSeconds(5));
        });

        // The slim builder leaves HTTPS out. The proxy can need it to reach this server through a network with other computers.
        builder.WebHost.UseKestrelHttpsConfiguration();
        AddServices(builder.Services, settings);
        builder.Services.AddHostedService(static services => services.GetRequiredService<DownloadCounter>());
        builder.Services.AddHostedService<RegistryMaintenance>();
        builder.Services.ConfigureHttpJsonOptions(static options => options.SerializerOptions.TypeInfoResolverChain.Insert(0, RegistryJsonContext.Default));
        builder.Services.AddProblemDetails(static options => options.CustomizeProblemDetails = static context =>
            context.ProblemDetails.Extensions.TryAdd("code", context.HttpContext.Response.StatusCode switch
            {
                StatusCodes.Status404NotFound => "not_found",
                StatusCodes.Status413PayloadTooLarge => "package_too_large",
                >= 500 => "internal_error",
                _ => "invalid_request"
            }));
        AddRateLimits(builder.Services, settings);

        var app = builder.Build();
        PackagePublisher.EmptyUploads(settings, app.Services.GetRequiredService<TimeProvider>().GetUtcNow());
        app.Services.GetRequiredService<RegistryTrust>().PublishRoots(settings.RootsPath);
        app.Services.GetRequiredService<TargetsPublisher>().RenewAsync(CancellationToken.None).GetAwaiter().GetResult();
        AddDefaultHeaders(app, settings);
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        if (settings.TrustedProxies.Count != 0)
        {
            var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto };
            forwarded.KnownIPNetworks.Clear();
            forwarded.KnownProxies.Clear();
            foreach (var network in settings.TrustedProxies)
            {
                forwarded.KnownIPNetworks.Add(network);
            }

            app.UseForwardedHeaders(forwarded);
        }

        app.Use(WriteProblems);
        app.UseRouting();
        app.UseRateLimiter();
        RegistryEndpoints.Map(app);
        return app;
    }

    /// <summary>Registers the services that the server and the administration commands share.</summary>
    internal static void AddServices(IServiceCollection services, RegistrySettings settings)
    {
        Directory.CreateDirectory(settings.UploadsPath);
        Directory.CreateDirectory(settings.PackagesPath);
        services.AddDataProtection().SetApplicationName("vela-registry").PersistKeysToFileSystem(new DirectoryInfo(settings.ProtectionPath));
        services.AddSingleton(settings);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(static provider => new RegistryDatabase(provider.GetRequiredService<RegistrySettings>().DatabasePath));
        services.AddSingleton(static provider =>
        {
            var options = provider.GetRequiredService<RegistrySettings>();
            return RegistryTrust.Load(options.KeysPath, options.RootsPath, provider.GetRequiredService<TimeProvider>().GetUtcNow());
        });
        services.AddSingleton<TargetsPublisher>();
        services.AddSingleton<PackageCatalog>();
        services.AddSingleton<PackageManager>();
        services.AddSingleton<PackageRemover>();
        services.AddSingleton<PublishQuota>();
        services.AddSingleton<PackagePublisher>();
        services.AddSingleton<UploadSlots>();
        services.AddSingleton<FailureThrottle>();
        services.AddSingleton<AccountService>();
        services.AddSingleton<RequestGuard>();
        services.AddSingleton<SecurityLog>();
        services.AddSingleton<DownloadCounter>();
    }

    /// <summary>Starts each line of the log with its time, unless the operator chose another format.</summary>
    private static void AddTime(ConsoleFormatterOptions options, string format)
    {
        if (options.TimestampFormat is null)
        {
            options.TimestampFormat = format;
            options.UseUtcTimestamp = true;
        }
    }

    private static void AddRateLimits(IServiceCollection services, RegistrySettings settings) => services.AddRateLimiter(options =>
    {
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, ClientKey>(context =>
        {
            var write = !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method);
            return PerMinute(new ClientKey(write, ClientNetwork.Of(context)), write ? settings.WriteRequestsPerMinute : settings.ReadRequestsPerMinute);
        });
        options.AddPolicy(RegistryEndpoints.AuthPolicy, context => PerMinute(new ClientKey(Write: true, ClientNetwork.Of(context)), settings.AuthRequestsPerMinute));

        options.OnRejected = static async (rejected, _) =>
        {
            var wait = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var time) ? Math.Max(1, (int)Math.Ceiling(time.TotalSeconds)) : 1;
            rejected.HttpContext.RequestServices.GetRequiredService<SecurityLog>().Limited(rejected.HttpContext);
            rejected.HttpContext.Response.Headers.RetryAfter = wait.ToString(CultureInfo.InvariantCulture);
            await RegistryProblem.Create(StatusCodes.Status429TooManyRequests, "rate_limited", $"Too many requests. Try again in {wait} s.")
                .ExecuteAsync(rejected.HttpContext);
        };
    });

    private static RateLimitPartition<ClientKey> PerMinute(ClientKey key, int permits) => RateLimitPartition.GetFixedWindowLimiter(
        key, _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });

    // The exception handler clears the headers of a failed response, so the defaults are added when it starts.
    private static void AddDefaultHeaders(WebApplication app, RegistrySettings settings)
    {
        Func<object, Task> add = state =>
        {
            var context = (HttpContext)state;
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            if (headers.ContentSecurityPolicy.Count == 0)
            {
                headers.ContentSecurityPolicy = ContentPolicy;
            }

            if (headers.CacheControl.Count == 0)
            {
                headers.CacheControl = "no-store";
            }

            if (settings.RequireHttps && context.Request.IsHttps)
            {
                // Other sites below this domain are not the registry's to decide on, so it does not include them.
                headers.StrictTransportSecurity = "max-age=31536000";
            }

            return Task.CompletedTask;
        };
        app.Use((context, next) =>
        {
            context.Response.OnStarting(add, context);
            return next(context);
        });
    }

    private static async Task WriteProblems(HttpContext context, RequestDelegate next)
    {
        try
        {
            await next(context);

            // The framework answers a body that it cannot read with only a status, and the status page adds the rest. A method or
            // a type of content that no route takes has an endpoint of its own, and it reaches nothing that could change.
            if (context.Response is { HasStarted: false, StatusCode: >= 400 and < 500, ContentType: null, ContentLength: null } && context.GetEndpoint() is RouteEndpoint)
            {
                context.RequestServices.GetRequiredService<SecurityLog>().Refused(context, Unreadable(context.Response.StatusCode));
            }
        }
        catch (RegistryProblem problem) when (!context.Response.HasStarted)
        {
            context.RequestServices.GetRequiredService<SecurityLog>().Refused(context, problem);
            context.Response.Headers.CacheControl = "no-store";
            RemoveCookie(context);
            if (problem.RetryAfter is { } wait)
            {
                context.Response.Headers.RetryAfter = Math.Max(1, (long)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            }

            await problem.ToResult().ExecuteAsync(context);
        }
        catch (BadHttpRequestException exception) when (!context.Response.HasStarted)
        {
            var problem = Unreadable(exception.StatusCode);
            context.RequestServices.GetRequiredService<SecurityLog>().Refused(context, problem);
            RemoveCookie(context);
            await problem.ToResult().ExecuteAsync(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client is gone; there is nobody to answer.
        }
    }

    /// <summary>Describes a request that the framework could not read. Its own text may quote the request, so it is not repeated.</summary>
    private static RegistryProblem Unreadable(int status) => status switch
    {
        StatusCodes.Status413PayloadTooLarge => new RegistryProblem(status, "package_too_large", "The request body is too large."),
        StatusCodes.Status408RequestTimeout => new RegistryProblem(status, "upload_timeout", "The request body arrived too slowly."),
        _ => new RegistryProblem(status, "invalid_request", "The request is malformed.")
    };

    /// <summary>
    /// Keeps a refusal from replacing the cookie of the browser: the request can have renewed a session whose token another
    /// one replaced since then.
    /// When the token is still good, the browser keeps the older expiry until a later renewal.
    /// </summary>
    private static void RemoveCookie(HttpContext context) => context.Response.Headers.SetCookie = default;

    private readonly record struct ClientKey(bool Write, ulong Network);
}
