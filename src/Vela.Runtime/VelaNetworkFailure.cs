using System.Net.Sockets;
using System.Security.Cryptography;

namespace Vela.Runtime;

/// <summary>Turns the exceptions of HTTP, gRPC and sockets into failures that a Vela program can catch.</summary>
public static class VelaNetworkFailure
{
    /// <summary>
    /// Creates the Vela failure for <paramref name="error"/>. It is called from the filter of a catch, so an operation
    /// that succeeds does no extra work.
    /// </summary>
    /// <param name="error">The exception that left the library.</param>
    /// <param name="sourceLocation">The Vela source location as <c>file:line:column</c>, when known.</param>
    /// <returns>The failure to throw, or null when the exception must continue as it is.</returns>
    public static VelaRuntimeException? Translate(Exception error, string? sourceLocation) => error switch
    {
        VelaNetworkException { SourceLocation: null } when sourceLocation is not null => new VelaNetworkException(error.Message, sourceLocation, error),
        VelaRuntimeException => null,
        HttpRequestException or SocketException or IOException or TimeoutException or UnauthorizedAccessException or CryptographicException
            or ArgumentException or InvalidOperationException or FormatException or NotSupportedException
            => new VelaNetworkException(VelaFailure.Explain(error), sourceLocation, error),
        _ => null
    };

    /// <summary>Rejects an empty text that an operation needs.</summary>
    public static void RequireText(string? value, string name, string? sourceLocation)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new VelaNetworkException($"The {name} cannot be empty.", sourceLocation);
        }
    }
}
