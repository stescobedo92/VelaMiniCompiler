using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Vela.Runtime;

namespace Vela.Http;

/// <summary>HTTP response with status code and body.</summary>
public sealed record VelaHttpResponse(int StatusCode, string Body);

/// <summary>HTTP response with status code, body, response headers, and the final URL after redirects.</summary>
/// <param name="StatusCode">The HTTP status code.</param>
/// <param name="Body">The response body decoded as UTF-8 text.</param>
/// <param name="Headers">Response and content headers, one <c>Name: Value</c> pair per line.</param>
/// <param name="FinalUrl">The URL of the response actually received, after any redirects were followed.</param>
public sealed record VelaHttpDetailedResponse(int StatusCode, string Body, string Headers, string FinalUrl)
{
    private HttpBody _payload = new(Body);

    internal VelaHttpDetailedResponse(int status, HttpBody body, string headers, string url)
        : this(status, "", headers, url) => _payload = body;

    internal HttpBody Payload => _payload;

    /// <summary>Gets the response as text. A copy with a new body replaces any encoded bytes too.</summary>
    public string Body { get => _payload.Text; init => _payload = new(value); }

    /// <summary>Reads the response as a typed JSON value without an intermediate text.</summary>
    public Option<T> DeserializeJson<T, TFormat>() where TFormat : struct, IVelaJson<T> => _payload.Deserialize<T, TFormat>();

    /// <summary>Reads the response with the field diagnostics of json.read or json.read_partial.</summary>
    public Result<T, string> ReadJson<T, TFormat>(bool isPartial) where TFormat : struct, IVelaJson<T> => _payload.Read<T, TFormat>(isPartial);

    /// <summary>Gets the address that a response of this server points to.</summary>
    internal string? Location { get; init; }

    /// <summary>Gets whether the program built this response, and did not receive it from another server.</summary>
    internal bool IsOwn => FinalUrl.Length == 0;
}

/// <summary>
/// TLS-capable HTTP client for structured requests. Requests share one pooled handler (instead of a client
/// per call, which exhausts sockets) that decompresses responses; redirects are followed manually so
/// only headers without secrets reach another origin, and buffered response bodies are capped.
/// </summary>
public static class VelaHttpClient
{
    private const int DefaultMaxRedirects = 10;
    private const int MaxRedirectLimit = 50;

    /// <summary>Maximum response body bytes buffered by <see cref="Send"/> (32 MiB); larger bodies must use <see cref="OpenStream"/>.</summary>
    public const long MaxBufferedResponseBytes = 32L * 1024 * 1024;

    // The only headers that follow a redirect to another origin, or from https to http. Every service invents a name for
    // its keys, so a list of the secret ones is never complete.
    private static readonly HashSet<string> PublicHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Accept", "Accept-Encoding", "Accept-Language", "Cache-Control", "Content-Encoding", "Content-Language", "Content-Type",
        "If-Modified-Since", "If-None-Match", "Range", "User-Agent"
    };

    private static readonly SocketsHttpHandler SharedHandler = new()
    {
        // Redirects are followed manually, because the headers of the request can have keys for its first origin.
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,

        // Every request of the program shares this handler. The session of one user must not go in the request of another one.
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromSeconds(PoolSetting("VELA_HTTP_LIFETIME_SECONDS", 120, 86400)),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(PoolSetting("VELA_HTTP_IDLE_SECONDS", 60, 86400)),
        MaxConnectionsPerServer = PoolSetting("VELA_HTTP_CONNECTIONS", int.MaxValue, 65536)
    };

    internal static int PoolSetting(string name, int fallback, int maximum) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            && value > 0 && value <= maximum ? value : fallback;

    private static readonly HttpClient SharedClient = new(SharedHandler, disposeHandler: false)
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    /// <summary>Performs an HTTP GET and returns the response body.</summary>
    public static string Get(string url, int timeoutMs = 30000, string? sourceLocation = null) =>
        GetAsync(url, timeoutMs, null, sourceLocation).GetAwaiter().GetResult();

    /// <summary>Performs a cancellable, time- and size-bounded GET without blocking a worker.</summary>
    public static async Task<string> GetAsync(string url, int timeoutMs, VelaCancellation? cancellation, string? sourceLocation = null) =>
        (await SendCoreAsync("GET", url, null, "", timeoutMs, DefaultMaxRedirects, cancellation, sourceLocation, detailed: false)
            .ConfigureAwait(false)).Body;

    /// <summary>Performs an HTTP POST and returns the response body.</summary>
    public static string Post(string url, string body, string contentType = "application/json", int timeoutMs = 30000, string? sourceLocation = null) =>
        PostAsync(url, body, contentType, timeoutMs, null, sourceLocation).GetAwaiter().GetResult();

    /// <summary>Performs a cancellable POST with the success-status check of request_post.</summary>
    public static async Task<string> PostAsync(string url, string body, string contentType, int timeoutMs, VelaCancellation? cancellation,
        string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        VelaNetworkFailure.RequireText(contentType, "type of the body", sourceLocation);
        var headers = AddHeader("", "Content-Type", contentType, sourceLocation);
        var response = await SendCoreAsync("POST", url, body, headers, timeoutMs, DefaultMaxRedirects, cancellation,
            sourceLocation, detailed: false).ConfigureAwait(false);
        if (response.StatusCode is < 200 or > 299)
        {
            // Preserve the historical request_post contract: non-success responses throw instead of returning a body.
            throw new VelaNetworkException($"Response status code does not indicate success: {response.StatusCode} ({(HttpStatusCode)response.StatusCode}).", sourceLocation);
        }

        return response.Body;
    }

    /// <summary>Performs an HTTP GET and returns the status code and body.</summary>
    public static VelaHttpResponse GetWithHeaders(string url, int timeoutMs = 30000, string? sourceLocation = null)
    {
        var response = Send("GET", url, body: null, headersText: string.Empty, timeoutMs, DefaultMaxRedirects, sourceLocation);
        return new VelaHttpResponse(response.StatusCode, response.Body);
    }

    /// <summary>
    /// Sends one HTTP request and returns the status, body, headers, and final URL. Redirects (301, 302, 303,
    /// 307, 308) are followed up to <paramref name="maxRedirects"/> times; pass zero to inspect a redirect
    /// response itself. A redirect cannot replay a nonempty body to a different origin.
    /// Non-success status codes are returned, not thrown, so callers decide what counts as
    /// a failure.
    /// </summary>
    /// <param name="method">One of GET, POST, PUT, PATCH, DELETE, HEAD, or OPTIONS.</param>
    /// <param name="url">The absolute http or https URL.</param>
    /// <param name="body">The UTF-8 request body, or null for a bodyless request.</param>
    /// <param name="headersText">Request headers, one <c>Name: Value</c> pair per line; empty for none.</param>
    /// <param name="timeoutMs">The whole-request timeout in milliseconds.</param>
    /// <param name="maxRedirects">The maximum redirects to follow (0 to 50).</param>
    /// <param name="sourceLocation">The Vela source location as <c>file:line:column</c>, when known.</param>
    /// <returns>The detailed response.</returns>
    /// <exception cref="VelaNetworkException">The request is not valid, or no complete response arrived in time.</exception>
    public static VelaHttpDetailedResponse Send(string method, string url, string? body, string headersText, int timeoutMs = 30000,
        int maxRedirects = DefaultMaxRedirects, string? sourceLocation = null) =>
        SendAsync(method, url, body, headersText, timeoutMs, maxRedirects, null, sourceLocation).GetAwaiter().GetResult();

    /// <summary>Sends a detailed request with one deadline and caller cancellation across redirects and all body reads.</summary>
    public static Task<VelaHttpDetailedResponse> SendAsync(string method, string url, string? body, string headersText, int timeoutMs,
        int maxRedirects, VelaCancellation? cancellation, string? sourceLocation = null) =>
        SendCoreAsync(method, url, body, headersText, timeoutMs, maxRedirects, cancellation, sourceLocation, detailed: true);

    private static async Task<VelaHttpDetailedResponse> SendCoreAsync(string method, string url, string? body, string headersText, int timeoutMs,
        int maxRedirects, VelaCancellation? cancellation, string? sourceLocation, bool detailed)
    {
        ArgumentNullException.ThrowIfNull(headersText);
        try
        {
            ValidateTimeout(timeoutMs);
            ValidateMaxRedirects(maxRedirects);
            ValidateHttpUrl(url);
            using var timeout = Deadline(timeoutMs, cancellation);
            var (response, finalUrl) = await SendFollowingRedirectsAsync(method, url, body, ParseHeaders(headersText), maxRedirects, timeout.Token)
                .ConfigureAwait(false);
            using (response)
            {
                var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                var payload = await HttpBody.ReadAsync(stream, response.Content.Headers.ContentLength, (int)MaxBufferedResponseBytes,
                    request: false, keepUtf8: detailed, timeout.Token).ConfigureAwait(false)
                    ?? throw new VelaNetworkException(
                        $"Response body exceeds the {MaxBufferedResponseBytes} byte buffered limit; use request_stream to consume it in chunks.");
                return new VelaHttpDetailedResponse((int)response.StatusCode, payload, detailed ? FormatHeaders(response) : "", finalUrl);
            }
        }
        catch (OperationCanceledException error) when (cancellation?.IsCancellationRequested == true)
        {
            throw new VelaCancellationException(sourceLocation, error);
        }
        catch (Exception error) when (Translate(error, timeoutMs, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Caller cancellation is handled separately from the network deadline.</summary>
    internal static VelaRuntimeException? Translate(Exception error, int timeoutMs, string? sourceLocation) => error is OperationCanceledException
        ? new VelaNetworkException($"The server did not answer in {timeoutMs} ms.", sourceLocation, error)
        : VelaNetworkFailure.Translate(error, sourceLocation);

    internal static CancellationTokenSource Deadline(int timeoutMs, VelaCancellation? cancellation)
    {
        if (cancellation is null)
        {
            return new CancellationTokenSource(timeoutMs);
        }

        var token = cancellation.Token;
        token.ThrowIfCancellationRequested();
        var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        linked.CancelAfter(timeoutMs);
        return linked;
    }

    // The local helpers honor the response charset and only GET requires a success status.
    internal static async Task<string> SendLocalAsync(string url, string? body)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var headers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        if (body is not null)
        {
            headers.Add("Content-Type", ["application/json; charset=utf-8"]);
        }

        var (response, _) = await SendFollowingRedirectsAsync(body is null ? "GET" : "POST", url, body, headers,
            MaxRedirectLimit, timeout.Token).ConfigureAwait(false);
        using (response)
        {
            if (body is null)
            {
                response.EnsureSuccessStatusCode();
            }

            await response.Content.LoadIntoBufferAsync(MaxBufferedResponseBytes, timeout.Token).ConfigureAwait(false);
            return await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        }
    }

    private static async Task<(HttpResponseMessage Response, string Url)> SendFollowingRedirectsAsync(
        string method,
        string url,
        string? body,
        Dictionary<string, string[]> headers,
        int maxRedirects,
        CancellationToken cancellationToken)
    {
        var currentMethod = ParseMethod(method);
        var currentUrl = new Uri(url);
        var currentBody = body;
        var currentHeaders = headers;
        for (var followed = 0; ; followed++)
        {
            using var request = BuildRequest(currentMethod, currentUrl, currentBody, currentHeaders);
            var response = await SharedClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status is not (301 or 302 or 303 or 307 or 308)
                || followed >= maxRedirects
                || response.Headers.Location is not { } location)
            {
                return (response, currentUrl.ToString());
            }

            Uri next;
            using (response)
            {
                next = new Uri(currentUrl, location);
                ValidateHttpUrl(next.ToString());
            }

            // 303 always becomes a bodyless GET (except HEAD); 301/302 rewrite POST the same way, as browsers do.
            if (status == 303 && currentMethod != HttpMethod.Head
                || status is 301 or 302 && currentMethod == HttpMethod.Post)
            {
                currentMethod = HttpMethod.Get;
                currentBody = null;
                currentHeaders = WithoutContentHeaders(currentHeaders);
            }

            if (!string.Equals(next.Authority, currentUrl.Authority, StringComparison.OrdinalIgnoreCase)
                || currentUrl.Scheme != next.Scheme)
            {
                if (!string.IsNullOrEmpty(currentBody))
                {
                    throw new VelaNetworkException("A redirect cannot forward a request body to another origin.");
                }

                currentHeaders = currentHeaders.Where(static header => PublicHeaders.Contains(header.Key)).ToDictionary(StringComparer.OrdinalIgnoreCase);
            }

            currentUrl = next;
        }
    }

    private static Dictionary<string, string[]> WithoutContentHeaders(Dictionary<string, string[]> headers)
    {
        string[] contentHeaders =
        [
            "Content-Type", "Content-Length", "Content-Disposition", "Content-Encoding", "Content-Language",
            "Content-Location", "Content-MD5", "Content-Range", "Expires", "Last-Modified"
        ];
        var filtered = new Dictionary<string, string[]>(headers, StringComparer.OrdinalIgnoreCase);
        foreach (var name in contentHeaders)
        {
            filtered.Remove(name);
        }

        return filtered;
    }

    /// <summary>
    /// Sends a GET with <see cref="HttpCompletionOption.ResponseHeadersRead"/> and returns a stream over the
    /// body so large responses can be consumed chunk by chunk without buffering them whole in memory.
    /// </summary>
    /// <param name="url">The absolute http or https URL.</param>
    /// <param name="headersText">Request headers, one <c>Name: Value</c> pair per line; empty for none.</param>
    /// <param name="timeoutMs">Timeout applied until response headers arrive and then to each individual read.</param>
    /// <param name="maxRedirects">The maximum redirects to follow (0 to 50).</param>
    /// <param name="sourceLocation">The Vela source location as <c>file:line:column</c>, when known.</param>
    /// <returns>A disposable response stream; dispose it when the body no longer needs reading.</returns>
    /// <exception cref="VelaNetworkException">The request is not valid, or no response arrived in time.</exception>
    public static VelaHttpResponseReader OpenStream(string url, string headersText, int timeoutMs = 30000, int maxRedirects = DefaultMaxRedirects,
        string? sourceLocation = null) =>
        OpenStreamAsync(url, headersText, timeoutMs, maxRedirects, null, sourceLocation).GetAwaiter().GetResult();

    /// <summary>Opens a response stream with cancellation through the headers. Each read has its own deadline and cancellation.</summary>
    public static async Task<VelaHttpResponseReader> OpenStreamAsync(string url, string headersText, int timeoutMs, int maxRedirects,
        VelaCancellation? cancellation, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(headersText);
        HttpResponseMessage? response = null;
        try
        {
            ValidateTimeout(timeoutMs);
            ValidateMaxRedirects(maxRedirects);
            ValidateHttpUrl(url);
            using var timeout = Deadline(timeoutMs, cancellation);
            (response, var finalUrl) = await SendFollowingRedirectsAsync("GET", url, null, ParseHeaders(headersText), maxRedirects, timeout.Token)
                .ConfigureAwait(false);
            var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var reader = new VelaHttpResponseReader(response, stream, (int)response.StatusCode, FormatHeaders(response), finalUrl, timeoutMs);
            response = null; // Ownership transferred to the reader.
            return reader;
        }
        catch (OperationCanceledException error) when (cancellation?.IsCancellationRequested == true)
        {
            throw new VelaCancellationException(sourceLocation, error);
        }
        catch (Exception error) when (Translate(error, timeoutMs, sourceLocation) is { } failure)
        {
            throw failure;
        }
        finally
        {
            response?.Dispose();
        }
    }

    /// <summary>Validates that <paramref name="url"/> uses http or https.</summary>
    public static void ValidateHttpUrl(string url)
    {
        VelaNetworkFailure.RequireText(url, "URL", sourceLocation: null);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            throw new VelaNetworkException($"URL '{url}' is not a valid absolute URI.");
        }

        if (uri.Scheme is not "http" and not "https")
        {
            throw new VelaNetworkException($"URL scheme '{uri.Scheme}' is not supported. Only http and https are allowed.");
        }
    }

    /// <summary>
    /// Adds a header to the text that <see cref="Send"/> receives. A program that joins the texts itself lets the author of
    /// a value add more headers with a line break.
    /// </summary>
    /// <param name="headers">The headers so far, or an empty text.</param>
    /// <param name="name">The name of the header.</param>
    /// <param name="value">Visible ASCII characters and spaces.</param>
    /// <param name="sourceLocation">The Vela source location as <c>file:line:column</c>, when known.</param>
    public static string AddHeader(string headers, string name, string value, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(headers);
        return VelaHttpResults.FindMistake(name, value) is { } mistake
            ? throw new VelaNetworkException(mistake, sourceLocation)
            : $"{headers}{(headers.Length == 0 || headers.EndsWith('\n') ? "" : "\n")}{name}: {value}\n";
    }

    internal static Dictionary<string, string[]> ParseHeaders(string headersText)
    {
        var number = 0;
        var headers = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in headersText.AsSpan().EnumerateLines())
        {
            number++;
            var line = rawLine.Trim();
            if (line.IsEmpty)
            {
                continue;
            }

            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                throw new VelaNetworkException($"Line {number} of the headers is not in 'Name: Value' form.");
            }

            var name = line[..colon].Trim().ToString();
            var value = line[(colon + 1)..].Trim().ToString();
            if (!headers.TryGetValue(name, out var values))
            {
                values = [];
                headers.Add(name, values);
            }

            values.Add(value);
        }

        return headers.ToDictionary(static pair => pair.Key, static pair => pair.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
    }

    private static HttpRequestMessage BuildRequest(HttpMethod httpMethod, Uri url, string? body, Dictionary<string, string[]> headers)
    {
        var request = new HttpRequestMessage(httpMethod, url);
        try
        {
            if (body is not null)
            {
                request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            }

            foreach (var (name, values) in headers)
            {
                // Content headers (Content-Type and friends) belong on the content, everything else on the request.
                if (request.Content is not null && request.Content.Headers.TryAddWithoutValidation(name, values))
                {
                    continue;
                }

                if (!request.Headers.TryAddWithoutValidation(name, values))
                {
                    throw new VelaNetworkException($"HTTP header '{name}' is a content header and requires a request body.");
                }
            }

            if (!request.Headers.Contains("Accept"))
            {
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
            }

            return request;
        }
        catch
        {
            request.Dispose();
            throw;
        }
    }

    private static HttpMethod ParseMethod(string method)
    {
        VelaNetworkFailure.RequireText(method, "method of the request", sourceLocation: null);
        return method.Trim().ToUpper(CultureInfo.InvariantCulture) switch
        {
            "GET" => HttpMethod.Get,
            "POST" => HttpMethod.Post,
            "PUT" => HttpMethod.Put,
            "PATCH" => HttpMethod.Patch,
            "DELETE" => HttpMethod.Delete,
            "HEAD" => HttpMethod.Head,
            "OPTIONS" => HttpMethod.Options,
            _ => throw new VelaNetworkException($"HTTP method '{method}' is not supported. Use GET, POST, PUT, PATCH, DELETE, HEAD, or OPTIONS.")
        };
    }

    private static string FormatHeaders(HttpResponseMessage response)
    {
        var builder = new StringBuilder();
        foreach (var header in response.Headers)
        {
            AppendHeader(builder, header);
        }

        foreach (var header in response.Content.Headers)
        {
            AppendHeader(builder, header);
        }

        return builder.ToString();

        static void AppendHeader(StringBuilder builder, KeyValuePair<string, IEnumerable<string>> header)
        {
            foreach (var value in header.Value)
            {
                builder.Append(header.Key).Append(": ").Append(value).Append('\n');
            }
        }
    }

    private static void ValidateTimeout(int timeoutMs)
    {
        if (timeoutMs <= 0)
        {
            throw new VelaNetworkException("Timeout must be positive.");
        }
    }

    private static void ValidateMaxRedirects(int maxRedirects)
    {
        if ((uint)maxRedirects > MaxRedirectLimit)
        {
            throw new VelaNetworkException($"Redirect limit must be between 0 and {MaxRedirectLimit}.");
        }
    }
}

/// <summary>
/// Streams an HTTP response body as UTF-8 text chunks. Decoding is incremental, so a multi-byte character
/// split across two reads is completed by the next one, exactly like the TCP text reader.
/// </summary>
public sealed class VelaHttpResponseReader : IDisposable
{
    private readonly HttpResponseMessage _response;
    private readonly Stream _stream;
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly int _readTimeoutMs;
    private int _reading;
    private bool _ended;
    private bool _disposed;

    internal VelaHttpResponseReader(
        HttpResponseMessage response,
        Stream stream,
        int statusCode,
        string headers,
        string finalUrl,
        int readTimeoutMs = 30000)
    {
        _response = response;
        _stream = stream;
        _readTimeoutMs = readTimeoutMs;
        StatusCode = statusCode;
        Headers = headers;
        FinalUrl = finalUrl;
    }

    /// <summary>Gets the HTTP status code of the response being streamed.</summary>
    public int StatusCode { get; }

    /// <summary>Gets the response headers, one <c>Name: Value</c> pair per line.</summary>
    public string Headers { get; }

    /// <summary>Gets the URL of the response actually received, after redirects.</summary>
    public string FinalUrl { get; }

    /// <summary>
    /// Reads at most <paramref name="maximumBytes"/> bytes per network read. If a read contains only
    /// part of a character, completes it under the same deadline. Only end of stream returns empty.
    /// </summary>
    /// <param name="maximumBytes">The maximum bytes to read (1 to 16 MiB).</param>
    /// <param name="sourceLocation">The Vela source location as <c>file:line:column</c>, when known.</param>
    /// <returns>The decoded chunk, or an empty string at end of stream.</returns>
    /// <exception cref="VelaNetworkException">The stream is closed, or the connection failed or was silent too long.</exception>
    public string ReadText(int maximumBytes, string? sourceLocation = null) =>
        ReadTextAsync(maximumBytes, null, sourceLocation).GetAwaiter().GetResult();

    /// <summary>Reads at most maximumBytes per network read, completing a split character before returning. Only EOF returns empty.</summary>
    public async Task<string> ReadTextAsync(int maximumBytes, VelaCancellation? cancellation, string? sourceLocation = null)
    {
        if (_disposed)
        {
            throw new VelaNetworkException("The response is closed.", sourceLocation);
        }

        if (maximumBytes is < 1 or > 16 * 1024 * 1024)
        {
            throw new VelaNetworkException("Chunk size must be between 1 and 16777216 bytes.", sourceLocation);
        }

        if (Interlocked.Exchange(ref _reading, 1) != 0)
        {
            throw new VelaNetworkException("The response already has a read in progress.", sourceLocation);
        }

        byte[]? bytes = null;
        try
        {
            if (_ended)
            {
                return string.Empty;
            }

            // Each read is time-bounded so a server that stalls mid-body cannot hang the caller forever.
            using var readTimeout = VelaHttpClient.Deadline(_readTimeoutMs, cancellation);
            bytes = ArrayPool<byte>.Shared.Rent(maximumBytes);
            while (true)
            {
                var read = await _stream.ReadAsync(bytes.AsMemory(0, maximumBytes), readTimeout.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    _ended = true;
                    return FlushTail();
                }

                var chars = ArrayPool<char>.Shared.Rent(Encoding.UTF8.GetMaxCharCount(read));
                try
                {
                    var decoded = _decoder.GetChars(bytes, 0, read, chars, 0, flush: false);
                    if (decoded != 0)
                    {
                        return new string(chars, 0, decoded);
                    }
                }
                finally
                {
                    ArrayPool<char>.Shared.Return(chars, clearArray: true);
                }
            }
        }
        catch (OperationCanceledException error) when (cancellation?.IsCancellationRequested == true)
        {
            throw new VelaCancellationException(sourceLocation, error);
        }
        catch (OperationCanceledException error)
        {
            throw new VelaNetworkException($"Reading the response body timed out after {_readTimeoutMs} ms.", sourceLocation, error);
        }
        catch (Exception error) when (VelaNetworkFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
        finally
        {
            if (bytes is not null)
            {
                ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
            }

            Volatile.Write(ref _reading, 0);
        }
    }

    private string FlushTail()
    {
        Span<char> tail = stackalloc char[4];
        var decoded = _decoder.GetChars(ReadOnlySpan<byte>.Empty, tail, flush: true);
        return decoded == 0 ? string.Empty : new string(tail[..decoded]);
    }

    /// <summary>Releases the response, its stream, and any client created for this request.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stream.Dispose();
        _response.Dispose();
    }
}
