using System.Net;

namespace Vela.Packages;

/// <summary>Sends a request again when the network or the registry failed in a way that usually passes.</summary>
/// <remarks>
/// A connection that is refused or breaks, HTTP 429 and HTTP 5xx count. A name that does not exist, a certificate that is not
/// valid and a registry that does not answer do not: the first two stay, and waiting again for the third one only takes longer.
/// All the attempts share the time limit of the request.
/// </remarks>
internal sealed class TransientRetryHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private const int MaxAttempts = 3;

    // A registry that asks for more gets its answer shown: nobody expects a command to be silent for that long.
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(5);

    /// <summary>Gets or sets the wait before the second attempt. The third one waits four times as long.</summary>
    public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var wait = Delay;
        for (var attempt = 1; attempt < MaxAttempts && request.Method == HttpMethod.Get; attempt++)
        {
            var asked = TimeSpan.Zero;
            try
            {
                var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
                asked = ReadRetryAfter(response);
                if (!IsTransient(response.StatusCode) || asked > MaxWait)
                {
                    return response;
                }

                response.Dispose();
            }
            catch (HttpRequestException exception) when (IsTransient(exception.HttpRequestError))
            {
                // The next attempt, or the last one outside the loop, says what happened.
            }

            await Task.Delay(asked > wait ? asked : wait, cancellationToken).ConfigureAwait(false);
            wait *= 4;
        }

        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsTransient(HttpStatusCode status) => status is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError;

    private static bool IsTransient(HttpRequestError error) =>
        error is HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded or HttpRequestError.HttpProtocolError;

    private static TimeSpan ReadRetryAfter(HttpResponseMessage response) => response.Headers.RetryAfter switch
    {
        { Delta: { } delta } => delta,
        { Date: { } date } => date - DateTimeOffset.UtcNow,
        _ => TimeSpan.Zero
    };
}
