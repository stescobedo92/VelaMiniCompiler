using System.IO.Compression;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features.Authentication;
using Microsoft.Net.Http.Headers;

namespace Vela.Http;

public sealed partial class HttpServer
{
    private int _concurrency;
    private int _active;

    /// <summary>Rejects excess concurrent work instead of growing an unbounded request queue.</summary>
    public void SetConcurrency(int maximum)
    {
        BeforeStart();
        _concurrency = maximum is > 0 and <= 65536 ? maximum : throw Mistake("Concurrent requests must be between 1 and 65536.");
    }

    private void ConfigureConcurrency(WebApplication app)
    {
        if (_concurrency == 0)
        {
            return;
        }

        app.Use(async (context, next) =>
        {
            var count = Interlocked.Increment(ref _active);
            try
            {
                if (count > _concurrency)
                {
                    await RejectAsync(context, StatusCodes.Status503ServiceUnavailable, "{\"error\":\"busy\"}", 1);
                    return;
                }

                await next(context);
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        });
    }

    /// <summary>Caches a public, request-independent GET result for up to one hour. Filters still run on every request.</summary>
    public void CachedGet(string path, int seconds, Func<string> handler)
    {
        BeforeStart();
        ArgumentNullException.ThrowIfNull(handler);
        if (seconds is < 1 or > 3600)
        {
            throw Mistake("A cached GET requires a lifetime of 1 to 3600 seconds.");
        }

        Map("GET", path, (_, _) => handler(), false, new PublicResponse(handler, TimeSpan.FromSeconds(seconds), Clock));
    }

    private static bool CanShare(HttpContext context) =>
        !context.Request.QueryString.HasValue && context.Request.Headers.Authorization.Count == 0 &&
        context.Request.Headers.Cookie.Count == 0 && context.Request.Headers.CacheControl.Count == 0 &&
        context.Features.Get<IHttpAuthenticationFeature>()?.User?.Identity?.IsAuthenticated != true;

    private sealed class PublicResponse(Func<string> handler, TimeSpan lifetime, TimeProvider clock)
    {
        private const int MaxBytes = 1024 * 1024;
        private sealed record Entry(long Created, byte[] Body, byte[]? Compressed);
        private Entry? _entry;

        public Task AnswerAsync(HttpContext context)
        {
            var current = Volatile.Read(ref _entry);
            if (current is null || clock.GetElapsedTime(current.Created) >= lifetime)
            {
                // Do not hold a lock while a user callback runs. Concurrent misses may refresh independently.
                var text = handler() ?? "";
                if (text.Length > MaxBytes || Encoding.UTF8.GetByteCount(text) > MaxBytes)
                {
                    return Write(context.Response, StatusCodes.Status200OK, text);
                }

                var bytes = Encoding.UTF8.GetBytes(text);
                current = new Entry(clock.GetTimestamp(), bytes, Compress(bytes));
                Volatile.Write(ref _entry, current);
            }

            var body = current.Body;
            if (current.Compressed is { } smaller)
            {
                context.Response.Headers.Append(HeaderNames.Vary, HeaderNames.AcceptEncoding);
                if (context.Request.GetTypedHeaders().AcceptEncoding?.Any(static encoding =>
                    encoding.Value.Equals("gzip", StringComparison.OrdinalIgnoreCase) && encoding.Quality is null or > 0) == true)
                {
                    body = smaller;
                    context.Response.Headers.ContentEncoding = "gzip";
                }
            }

            return Write(context.Response, StatusCodes.Status200OK, new HttpBody(body), type: null);
        }

        private static byte[]? Compress(byte[] bytes)
        {
            if (bytes.Length < 1024)
            {
                return null;
            }

            using var output = new MemoryStream();
            using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
            {
                gzip.Write(bytes);
            }

            return output.Length * 10 < bytes.Length * 9 ? output.ToArray() : null;
        }
    }
}
