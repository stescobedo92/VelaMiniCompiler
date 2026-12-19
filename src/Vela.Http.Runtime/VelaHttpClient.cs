using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Vela.Http;

/// <summary>HTTP response with status code and body.</summary>
public sealed record VelaHttpResponse(int StatusCode, string Body);

/// <summary>HTTP response with status code, body, response headers, and the final URL after redirects.</summary>
/// <param name="StatusCode">The HTTP status code.</param>
/// <param name="Body">The response body decoded as UTF-8 text.</param>
/// <param name="Headers">Response and content headers, one <c>Name: Value</c> pair per line.</param>
/// <param name="FinalUrl">The URL of the response actually received, after any redirects were followed.</param>
public sealed record VelaHttpDetailedResponse(int StatusCode, string Body, string Headers, string FinalUrl);

/// <summary>
/// TLS-capable HTTP client for structured requests. Requests share one pooled handler (instead of a client
/// per call, which exhausts sockets) that follows redirects and decompresses responses; per-request timeouts
/// use a linked cancellation token so the shared client stays reusable.
/// </summary>
public static class VelaHttpClient
{
    private const int DefaultMaxRedirects = 10;
    private const int MaxRedirectLimit = 50;

    private static readonly SocketsHttpHandler SharedHandler = new()
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = DefaultMaxRedirects,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    };

    private static readonly HttpClient SharedClient = new(SharedHandler, disposeHandler: false)
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    /// <summary>Performs an HTTP GET and returns the response body.</summary>
    public static string Get(string url, int timeoutMs = 30000) =>
        GetWithHeaders(url, timeoutMs).Body;

    /// <summary>Performs an HTTP POST and returns the response body.</summary>
    public static string Post(string url, string body, string contentType = "application/json", int timeoutMs = 30000)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        var response = Send("POST", url, body, $"Content-Type: {contentType}", timeoutMs, DefaultMaxRedirects);
        if (response.StatusCode is < 200 or > 299)
        {
            // Preserve the historical request_post contract: non-success responses throw instead of returning a body.
            throw new HttpRequestException($"Response status code does not indicate success: {response.StatusCode} ({(HttpStatusCode)response.StatusCode}).");
        }

        return response.Body;
    }

    /// <summary>Performs an HTTP GET and returns the status code and body.</summary>
    public static VelaHttpResponse GetWithHeaders(string url, int timeoutMs = 30000)
    {
        var response = Send("GET", url, body: null, headersText: string.Empty, timeoutMs, DefaultMaxRedirects);
        return new VelaHttpResponse(response.StatusCode, response.Body);
    }

    /// <summary>
    /// Sends one HTTP request and returns the status, body, headers, and final URL. Redirects (301, 302, 303,
    /// 307, 308) are followed up to <paramref name="maxRedirects"/> times; pass zero to inspect a redirect
    /// response itself. Non-success status codes are returned, not thrown, so callers decide what counts as
    /// a failure.
    /// </summary>
    /// <param name="method">One of GET, POST, PUT, PATCH, DELETE, HEAD, or OPTIONS.</param>
    /// <param name="url">The absolute http or https URL.</param>
    /// <param name="body">The UTF-8 request body, or null for a bodyless request.</param>
    /// <param name="headersText">Request headers, one <c>Name: Value</c> pair per line; empty for none.</param>
    /// <param name="timeoutMs">The whole-request timeout in milliseconds.</param>
    /// <param name="maxRedirects">The maximum redirects to follow (0 to 50).</param>
    /// <returns>The detailed response.</returns>
    public static VelaHttpDetailedResponse Send(string method, string url, string? body, string headersText, int timeoutMs = 30000, int maxRedirects = DefaultMaxRedirects)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ArgumentNullException.ThrowIfNull(headersText);
        ValidateTimeout(timeoutMs);
        ValidateMaxRedirects(maxRedirects);
        ValidateHttpUrl(url);
        using var request = BuildRequest(method, url, body, headersText);
        using var timeout = new CancellationTokenSource(timeoutMs);
        // Not 'using': the pooled shared client must survive the call; only owned clients are disposed below.
        var client = CreateClient(maxRedirects, out var ownsClient);
        try
        {
            using var response = client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).GetAwaiter().GetResult();
            var text = response.Content.ReadAsStringAsync(timeout.Token).GetAwaiter().GetResult();
            return new VelaHttpDetailedResponse((int)response.StatusCode, text, FormatHeaders(response), FinalUrl(response, url));
        }
        finally
        {
            if (ownsClient)
            {
                client.Dispose();
            }
        }
    }

    /// <summary>
    /// Sends a GET with <see cref="HttpCompletionOption.ResponseHeadersRead"/> and returns a stream over the
    /// body so large responses can be consumed chunk by chunk without buffering them whole in memory.
    /// </summary>
    /// <param name="url">The absolute http or https URL.</param>
    /// <param name="headersText">Request headers, one <c>Name: Value</c> pair per line; empty for none.</param>
    /// <param name="timeoutMs">Timeout applied until response headers arrive.</param>
    /// <param name="maxRedirects">The maximum redirects to follow (0 to 50).</param>
    /// <returns>A disposable response stream; dispose it when the body no longer needs reading.</returns>
    public static VelaHttpResponseReader OpenStream(string url, string headersText, int timeoutMs = 30000, int maxRedirects = DefaultMaxRedirects)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ArgumentNullException.ThrowIfNull(headersText);
        ValidateTimeout(timeoutMs);
        ValidateMaxRedirects(maxRedirects);
        ValidateHttpUrl(url);
        var request = BuildRequest("GET", url, body: null, headersText);
        var timeout = new CancellationTokenSource(timeoutMs);
        var client = CreateClient(maxRedirects, out var ownsClient);
        try
        {
            var response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).GetAwaiter().GetResult();
            var stream = response.Content.ReadAsStream(timeout.Token);
            return new VelaHttpResponseReader(
                response,
                stream,
                timeout,
                ownsClient ? client : null,
                (int)response.StatusCode,
                FormatHeaders(response),
                FinalUrl(response, url));
        }
        catch
        {
            request.Dispose();
            timeout.Dispose();
            if (ownsClient)
            {
                client.Dispose();
            }

            throw;
        }
    }

    /// <summary>Validates that <paramref name="url"/> uses http or https.</summary>
    public static void ValidateHttpUrl(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException($"URL '{url}' is not a valid absolute URI.", nameof(url));
        }

        if (uri.Scheme is not "http" and not "https")
        {
            throw new ArgumentException($"URL scheme '{uri.Scheme}' is not supported. Only http and https are allowed.", nameof(url));
        }
    }

    internal static Dictionary<string, string[]> ParseHeaders(string headersText)
    {
        var headers = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in headersText.AsSpan().EnumerateLines())
        {
            var line = rawLine.Trim();
            if (line.IsEmpty)
            {
                continue;
            }

            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                throw new ArgumentException($"HTTP header line '{line}' is not in 'Name: Value' form.", nameof(headersText));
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

    private static HttpRequestMessage BuildRequest(string method, string url, string? body, string headersText)
    {
        var httpMethod = ParseMethod(method);
        var headers = ParseHeaders(headersText);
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
                    throw new ArgumentException($"HTTP header '{name}' is a content header and requires a request body.", nameof(headersText));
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
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        return method.Trim().ToUpper(CultureInfo.InvariantCulture) switch
        {
            "GET" => HttpMethod.Get,
            "POST" => HttpMethod.Post,
            "PUT" => HttpMethod.Put,
            "PATCH" => HttpMethod.Patch,
            "DELETE" => HttpMethod.Delete,
            "HEAD" => HttpMethod.Head,
            "OPTIONS" => HttpMethod.Options,
            _ => throw new ArgumentException($"HTTP method '{method}' is not supported. Use GET, POST, PUT, PATCH, DELETE, HEAD, or OPTIONS.", nameof(method))
        };
    }

    private static HttpClient CreateClient(int maxRedirects, out bool ownsClient)
    {
        // The shared pooled client covers the default policy; a custom redirect cap needs its own handler.
        if (maxRedirects == DefaultMaxRedirects)
        {
            ownsClient = false;
            return SharedClient;
        }

        ownsClient = true;
        return new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = maxRedirects > 0,
            MaxAutomaticRedirections = Math.Max(1, maxRedirects),
            AutomaticDecompression = DecompressionMethods.All
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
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

    private static string FinalUrl(HttpResponseMessage response, string requestedUrl) =>
        response.RequestMessage?.RequestUri?.ToString() ?? requestedUrl;

    private static void ValidateTimeout(int timeoutMs)
    {
        if (timeoutMs <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(timeoutMs), "Timeout must be positive.");
        }
    }

    private static void ValidateMaxRedirects(int maxRedirects)
    {
        if ((uint)maxRedirects > MaxRedirectLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRedirects), $"Redirect limit must be between 0 and {MaxRedirectLimit}.");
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
    private readonly CancellationTokenSource _timeout;
    private readonly HttpClient? _ownedClient;
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private bool _ended;
    private bool _disposed;

    internal VelaHttpResponseReader(
        HttpResponseMessage response,
        Stream stream,
        CancellationTokenSource timeout,
        HttpClient? ownedClient,
        int statusCode,
        string headers,
        string finalUrl)
    {
        _response = response;
        _stream = stream;
        _timeout = timeout;
        _ownedClient = ownedClient;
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
    /// Reads at most <paramref name="maximumBytes"/> bytes and returns them decoded as text, or an empty
    /// string once the body is exhausted. A chunk may decode to fewer characters when it ends inside a
    /// multi-byte character; the remainder arrives with the next chunk.
    /// </summary>
    /// <param name="maximumBytes">The maximum bytes to read (1 to 16 MiB).</param>
    /// <returns>The decoded chunk, or an empty string at end of stream.</returns>
    public string ReadText(int maximumBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (maximumBytes is < 1 or > 16 * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumBytes), "Chunk size must be between 1 and 16777216 bytes.");
        }

        if (_ended)
        {
            return string.Empty;
        }

        var bytes = ArrayPool<byte>.Shared.Rent(maximumBytes);
        try
        {
            var read = _stream.Read(bytes, 0, maximumBytes);
            if (read == 0)
            {
                _ended = true;
                return FlushTail();
            }

            var chars = ArrayPool<char>.Shared.Rent(Encoding.UTF8.GetMaxCharCount(read));
            try
            {
                var decoded = _decoder.GetChars(bytes, 0, read, chars, 0, flush: false);
                return decoded == 0 ? string.Empty : new string(chars, 0, decoded);
            }
            finally
            {
                ArrayPool<char>.Shared.Return(chars);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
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
        _timeout.Dispose();
        _ownedClient?.Dispose();
    }
}
