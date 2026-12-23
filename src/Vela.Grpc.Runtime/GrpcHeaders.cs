using System.Buffers;
using Grpc.Core;

namespace Vela.Grpc;

/// <summary>
/// Checks the headers that a program sends. A character that HTTP does not allow makes the other side close the connection,
/// which ends every call that shares it.
/// </summary>
internal static class GrpcHeaders
{
    private static readonly SearchValues<char> NameCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789-_.");

    /// <summary>Adds a header with a text.</summary>
    /// <returns>What is wrong with it, or nothing if it was added.</returns>
    public static string? Add(Metadata headers, string name, string value)
    {
        name = name.ToLowerInvariant();
        if (name.Length == 0 || name.AsSpan().ContainsAnyExcept(NameCharacters))
        {
            return "The name of a header can contain only ASCII letters, digits, '-', '_', and '.'.";
        }

        if (name.StartsWith("grpc-", StringComparison.Ordinal) || name is "connection" or "content-length" or "content-type" or "host" or "te" or "transfer-encoding" or "upgrade")
        {
            return $"The header '{name}' belongs to the protocol.";
        }

        if (name.EndsWith("-bin", StringComparison.Ordinal))
        {
            return $"The header '{name}' needs bytes, because its name ends with '-bin'.";
        }

        if (value.AsSpan().ContainsAnyExceptInRange(' ', '~'))
        {
            return $"The value of the header '{name}' has a character that is not printable ASCII. Encode it, for example as Base64.";
        }

        headers.Add(name, value);
        return null;
    }
}
