using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Vela.Registry.Server;

/// <summary>Builds the registry host.</summary>
public static class RegistryApplication
{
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
        configure?.Invoke(builder);
        var settings = RegistrySettings.FromConfiguration(builder.Configuration);
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = MaxJsonBodyBytes;
        });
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
        app.Use(AddDefaultHeaders);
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
        services.AddSingleton<PackagePublisher>();
        services.AddSingleton<FailureThrottle>();
        services.AddSingleton<AccountService>();
        services.AddSingleton<RequestGuard>();
        services.AddSingleton<DownloadCounter>();
    }

    private static void AddRateLimits(IServiceCollection services, RegistrySettings settings) => services.AddRateLimiter(options =>
    {
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, ClientKey>(context =>
        {
            var write = !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method);
            return PerMinute(ClientKey.Create(context, write), write ? settings.WriteRequestsPerMinute : settings.ReadRequestsPerMinute);
        });
        options.AddPolicy(RegistryEndpoints.AuthPolicy, context => PerMinute(ClientKey.Create(context, write: true), settings.AuthRequestsPerMinute));
        options.AddConcurrencyLimiter(RegistryEndpoints.PublishPolicy, limiter =>
        {
            limiter.PermitLimit = settings.MaxConcurrentUploads;
            limiter.QueueLimit = 0;
        });
        options.OnRejected = static async (rejected, _) =>
        {
            var wait = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var time) ? Math.Max(1, (int)Math.Ceiling(time.TotalSeconds)) : 1;
            rejected.HttpContext.Response.Headers.RetryAfter = wait.ToString(CultureInfo.InvariantCulture);
            await RegistryProblem.Create(StatusCodes.Status429TooManyRequests, "rate_limited", $"Too many requests. Try again in {wait} s.")
                .ExecuteAsync(rejected.HttpContext);
        };
    });

    private static RateLimitPartition<ClientKey> PerMinute(ClientKey key, int permits) => RateLimitPartition.GetFixedWindowLimiter(
        key, _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });

    // The exception handler clears the headers of a failed response, so the defaults are added when it starts.
    private static Task AddDefaultHeaders(HttpContext context, RequestDelegate next)
    {
        context.Response.OnStarting(static state =>
        {
            var headers = ((HttpContext)state).Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            if (headers.CacheControl.Count == 0)
            {
                headers.CacheControl = "no-store";
            }

            return Task.CompletedTask;
        }, context);
        return next(context);
    }

    private static async Task WriteProblems(HttpContext context, RequestDelegate next)
    {
        try
        {
            await next(context);
        }
        catch (RegistryProblem problem) when (!context.Response.HasStarted)
        {
            context.Response.Headers.CacheControl = "no-store";
            if (problem.Status == StatusCodes.Status429TooManyRequests)
            {
                context.Response.Headers.RetryAfter = "900";
            }

            await problem.ToResult().ExecuteAsync(context);
        }
        catch (BadHttpRequestException exception) when (!context.Response.HasStarted)
        {
            // The exception text may quote the request, so it is not repeated.
            await (exception.StatusCode == StatusCodes.Status413PayloadTooLarge
                ? RegistryProblem.Create(exception.StatusCode, "package_too_large", "The request body is too large.")
                : RegistryProblem.Create(exception.StatusCode, "invalid_request", "The request is malformed.")).ExecuteAsync(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client is gone; there is nobody to answer.
        }
    }

    /// <summary>One client: an IPv4 address, or the /64 network that an IPv6 subscriber controls.</summary>
    private readonly record struct ClientKey(bool Write, ulong Address)
    {
        public static ClientKey Create(HttpContext context, bool write)
        {
            if (context.Connection.RemoteIpAddress is not { } address)
            {
                return new ClientKey(write, 0);
            }

            address = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
            Span<byte> bytes = stackalloc byte[16];
            address.TryWriteBytes(bytes, out _);
            return new ClientKey(
                write, address.AddressFamily == AddressFamily.InterNetwork ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt64BigEndian(bytes));
        }
    }
}
