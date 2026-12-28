using System.Net;
using System.Security.Authentication;
using Npgsql;

namespace Vela.Postgres;

/// <summary>Chooses the encryption of a connection string that does not name one.</summary>
internal static class VelaPostgresTls
{
    private const string SslModeKey = "SSL Mode";
    private const string GssModeKey = "GSS Encryption Mode";

    /// <summary>A program opens the same database many times, so the last answer saves reading the connection string again.</summary>
    private static volatile Choice? _last;

    /// <summary>
    /// Requires TLS and a certificate with the name of the server, unless the connection string has <c>SSL Mode</c> or
    /// every server is on this computer. The default of Npgsql encrypts only when the server offers it, and accepts any
    /// certificate, so whoever is on the network can answer in the place of the server.
    /// </summary>
    /// <param name="connectionString">The connection string of the program.</param>
    /// <param name="isDefault">Whether this method added <c>SSL Mode</c>.</param>
    /// <returns>The connection string to open.</returns>
    internal static string Apply(string connectionString, out bool isDefault)
    {
        var choice = _last;
        if (choice is null || !string.Equals(choice.Source, connectionString, StringComparison.Ordinal))
        {
            _last = choice = Choose(connectionString);
        }

        isDefault = choice.IsDefault;
        return choice.Target;
    }

    private static Choice Choose(string connectionString)
    {
        var options = new NpgsqlConnectionStringBuilder(connectionString);
        if (options.ShouldSerialize(SslModeKey) || IsLocal(options.Host))
        {
            return new Choice(connectionString, connectionString, IsDefault: false);
        }

        options.SslMode = SslMode.VerifyFull;
        if (!options.ShouldSerialize(GssModeKey))
        {
            // With a Kerberos ticket, Npgsql tries GSS before TLS, and then it never sees a certificate.
            options.GssEncryptionMode = GssEncryptionMode.Disable;
        }

        return new Choice(connectionString, options.ConnectionString, IsDefault: true);
    }

    /// <summary>Explains a connection that failed because of the encryption that <see cref="Apply"/> chose.</summary>
    /// <returns>The explained failure, or null when encryption is not the cause.</returns>
    internal static NpgsqlException? Explain(Exception error) =>
        IsTlsFailure(error)
            ? new NpgsqlException(
                $"{error.Message.TrimEnd('.')}. The connection string has no {SslModeKey}, so Vela requires TLS and a certificate that "
                + "this computer trusts, with the name of the server. Add Root Certificate=<file> if your own authority signed it.", error)
            : null;

    private static bool IsTlsFailure(Exception? error) => error switch
    {
        PostgresException => false,
        AuthenticationException => true,
        // Several servers: each one has its own failure.
        AggregateException several => several.InnerExceptions.Any(IsTlsFailure),
        // Npgsql has no code for a server that refuses to encrypt.
        NpgsqlException { InnerException: null } => error.Message.StartsWith("SSL connection requested", StringComparison.Ordinal),
        NpgsqlException => IsTlsFailure(error.InnerException),
        _ => false
    };

    /// <summary>Tells whether every server of <paramref name="hosts"/> is a loopback address or a Unix socket.</summary>
    internal static bool IsLocal(string? hosts) =>
        hosts is not null
        && (hosts.Contains(',', StringComparison.Ordinal) ? hosts.Split(',', StringSplitOptions.TrimEntries).All(IsLocalHost) : IsLocalHost(hosts));

    private static bool IsLocalHost(string host)
    {
        // A path must be complete: on Windows, "a:5432" is a relative path and also a server with its port.
        if (host.StartsWith('@') || Path.IsPathFullyQualified(host))
        {
            return true;
        }

        if (IPAddress.TryParse(host, out var address))
        {
            return IPAddress.IsLoopback(address);
        }

        // Npgsql takes a text with more colons as one name, so the part before the last one says nothing.
        var port = host.IndexOf(':', StringComparison.Ordinal);
        var name = port < 0 || port != host.LastIndexOf(':') ? host : host[..port];
        return name.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(name, out address) && IPAddress.IsLoopback(address));
    }

    private sealed record Choice(string Source, string Target, bool IsDefault);
}
