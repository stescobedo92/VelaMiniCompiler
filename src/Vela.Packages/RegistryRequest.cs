using System.Net;

namespace Vela.Packages;

/// <summary>Creates the requests to a registry, and tries again the ones that failed in a way that usually passes.</summary>
/// <remarks>
/// A connection that is refused or breaks, HTTP 429 and HTTP 5xx count. A name that does not exist, a certificate that is not
/// valid and a registry that does not answer do not: the first two stay, and waiting again for the third one only takes longer.
/// </remarks>
internal static class RegistryRequest
{
    private const int MaxAttempts = 3;

    // A registry that asks for more gets its answer shown: nobody expects a command to be silent for that long.
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(5);

    /// <summary>Creates a request for a document or an archive.</summary>
    /// <remarks>With HTTPS, a server that has HTTP/2 answers all the packages in one connection. Any other one gets HTTP/1.1.</remarks>
    public static HttpRequestMessage Get(Uri url) => new(HttpMethod.Get, url) { Version = HttpVersion.Version20 };

    /// <summary>Runs a request, and up to twice more when <see cref="VelaRegistryRestoreException.RetryAfter"/> says that it may work.</summary>
    /// <param name="request">The request with the reading of its answer. Each call starts from the beginning.</param>
    /// <param name="delay">The wait before the second attempt. The third one waits four times as long.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    public static async Task<T> RetryAsync<T>(Func<Task<T>> request, TimeSpan delay, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            TimeSpan asked;
            try
            {
                return await request().ConfigureAwait(false);
            }
            catch (VelaRegistryRestoreException exception) when (attempt < MaxAttempts && exception.RetryAfter <= MaxWait)
            {
                asked = exception.RetryAfter.Value;
            }

            await Task.Delay(asked > delay ? asked : delay, cancellationToken).ConfigureAwait(false);
            delay *= 4;
        }
    }

    /// <summary>Returns how long to wait at least before the request is sent again, or <see langword="null"/> when that would not help.</summary>
    public static TimeSpan? GetRetryAfter(HttpResponseMessage response) =>
        response.StatusCode is not (HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError) ? null
        : response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - DateTimeOffset.UtcNow,
            _ => TimeSpan.Zero
        };

    /// <inheritdoc cref="GetRetryAfter(HttpResponseMessage)"/>
    public static TimeSpan? GetRetryAfter(Exception exception) => exception switch
    {
        HttpRequestException { HttpRequestError: HttpRequestError.Unknown, InnerException: IOException inner } => GetRetryAfter(inner),
        HttpRequestException { HttpRequestError: var error } => GetRetryAfter(error),
        HttpIOException { HttpRequestError: var error } => GetRetryAfter(error),
        IOException => TimeSpan.Zero,
        _ => null
    };

    private static TimeSpan? GetRetryAfter(HttpRequestError error) =>
        error is HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded or HttpRequestError.HttpProtocolError ? TimeSpan.Zero : null;
}
