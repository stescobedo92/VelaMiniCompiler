using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Vela.Postgres;
using Vela.Runtime;
using Xunit;

namespace Vela.Postgres.Runtime.Tests;

/// <summary>Opens connections to a server with a certificate, over a real TLS handshake.</summary>
public sealed class PostgresTlsTests : IDisposable
{
    private const string Hint = "The connection string has no SSL Mode";
    private readonly Authority _authority = new();

    public void Dispose() => _authority.Dispose();

    [Fact]
    public void AValidCertificateIsAccepted()
    {
        var address = OwnAddress();
        using var server = new TlsServer(address, _authority.Issue(address.ToString()));
        VelaPostgres.Close(VelaPostgres.Open($"{server.ConnectionString};Root Certificate={_authority.File}"));
        Assert.Equal(1, server.Logins);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("expired")]
    [InlineData("authority")]
    [InlineData("self-signed")]
    [InlineData("none")]
    public void AnInvalidCertificateIsRejectedBeforeTheProgramSendsItsUser(string problem)
    {
        var address = OwnAddress();
        using var other = new Authority();
        using var server = new TlsServer(address, problem switch
        {
            "name" => _authority.Issue("db.example.com"),
            "expired" => _authority.Issue(address.ToString(), isExpired: true),
            "authority" => other.Issue(address.ToString()),
            "self-signed" => Authority.SelfSigned(address.ToString()),
            _ => null
        });
        var connection = $"{server.ConnectionString};Root Certificate={_authority.File}";

        var failure = Assert.Throws<VelaDatabaseException>(() => VelaPostgres.Open(connection, "app.vela:4:9"));
        Assert.Equal(("unavailable", "", "app.vela:4:9"), (failure.Kind, failure.Code, failure.SourceLocation));
        Assert.Contains(Hint, failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", failure.ToString(), StringComparison.Ordinal);

        // Two servers, and a migration that can try again.
        failure = Assert.Throws<VelaDatabaseException>(() => VelaPostgres.Open(connection.Replace("Host=", $"Host={server.Endpoint},", StringComparison.Ordinal)));
        Assert.Contains(Hint, failure.Message, StringComparison.Ordinal);
        var folder = Directory.CreateTempSubdirectory();
        Assert.Contains(Hint, Assert.Throws<VelaDatabaseException>(() => VelaPostgres.Recover(connection, folder.FullName, "one", revert: false)).Message, StringComparison.Ordinal);
        folder.Delete();
        Assert.Equal(0, server.Logins);
    }

    [Fact]
    public void ACertificateOfAnUnknownAuthorityIsRejectedWithoutARootCertificate()
    {
        var address = OwnAddress();
        using var server = new TlsServer(address, _authority.Issue(address.ToString()));
        Assert.Contains(Hint, Assert.Throws<VelaDatabaseException>(() => VelaPostgres.Open(server.ConnectionString)).Message, StringComparison.Ordinal);
        Assert.Equal(0, server.Logins);
    }

    [Theory]
    [InlineData("", "SSL Mode=VerifyFull;GSS Encryption Mode=Disable")]
    [InlineData("GSS Encryption Mode=Require", "GSS Encryption Mode=Require;SSL Mode=VerifyFull")]
    public void KerberosDoesNotReplaceTheCertificateUnlessTheProgramAsks(string mode, string expected)
    {
        Assert.Equal($"Host=db.example.com;{expected}", VelaPostgresTls.Apply($"Host=db.example.com;{mode}", out var isDefault));
        Assert.True(isDefault);
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "28P01")]
    public void AFailureAfterTheHandshakeHasNoHint(bool hasPassword, string code)
    {
        var address = OwnAddress();
        // The server asks for a password, or rejects the user.
        using var server = new TlsServer(address, _authority.Issue(address.ToString()), hasPassword
            ? [(byte)'E', 0, 0, 0, 30, .. "SERROR\0VERROR\0C28P01\0Mno\0\0"u8]
            : [(byte)'R', 0, 0, 0, 8, 0, 0, 0, 3]);
        var connection = $"{server.ConnectionString};Root Certificate={_authority.File}";
        var failure = Assert.Throws<VelaDatabaseException>(() =>
            VelaPostgres.Open(hasPassword ? connection : connection.Replace("Password=hunter2;", "", StringComparison.Ordinal)));
        Assert.Equal(("unavailable", code), (failure.Kind, failure.Code));
        Assert.DoesNotContain(Hint, failure.Message, StringComparison.Ordinal);
        Assert.Equal(1, server.Logins);
    }

    [Theory]
    [InlineData("SSL Mode=Require", true)]
    [InlineData("sslmode=prefer", true)]
    [InlineData("SslMode=Disable", false)]
    public void TheModeOfTheProgramIsRespected(string mode, bool hasCertificate)
    {
        var address = OwnAddress();
        using var server = new TlsServer(address, hasCertificate ? Authority.SelfSigned("db.example.com") : null);
        VelaPostgres.Close(VelaPostgres.Open($"{server.ConnectionString};{mode}"));
        Assert.Equal(1, server.Logins);
    }

    [Fact]
    public void AFailureOfTheModeOfTheProgramHasNoHint()
    {
        using var server = new TlsServer(IPAddress.Loopback, Authority.SelfSigned("db.example.com"));
        var failure = Assert.Throws<VelaDatabaseException>(() => VelaPostgres.Open($"{server.ConnectionString};SSL Mode=VerifyFull"));
        Assert.DoesNotContain(Hint, failure.Message, StringComparison.Ordinal);
        Assert.Equal(0, server.Logins);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AServerOnThisComputerNeedsNoCertificate(bool hasCertificate)
    {
        using var server = new TlsServer(IPAddress.Loopback, hasCertificate ? Authority.SelfSigned("db.example.com") : null);
        VelaPostgres.Close(VelaPostgres.Open(server.ConnectionString));
        Assert.Equal(1, server.Logins);
    }

    [Theory]
    [InlineData("localhost", true)]
    [InlineData("LOCALHOST:5433", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.8.8.8:5433", true)]
    [InlineData("::1", true)]
    [InlineData("[::1]:5433", true)]
    [InlineData("@vela", true)]
    [InlineData("localhost, 127.0.0.1:5433", true)]
    [InlineData("db.example.com", false)]
    [InlineData("db", false)]
    [InlineData("a:5432", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::ffff:10.0.0.5", false)]
    [InlineData("localhost.example.com", false)]
    [InlineData("127.0.0.1.example.com", false)]
    [InlineData("localhost,db.example.com", false)]
    [InlineData("localhost,", false)]
    [InlineData(" localhost", false)]
    [InlineData("::1:", false)]
    [InlineData("::1:db.example.com", false)]
    [InlineData("localhost:1:db.example.com", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyLoopbackAndSocketsAreLocal(string? hosts, bool isLocal) => Assert.Equal(isLocal, VelaPostgresTls.IsLocal(hosts));

    [Fact]
    public void ASocketFolderIsLocal() => Assert.True(VelaPostgresTls.IsLocal(Path.GetTempPath()));

    /// <summary>Gets an address of this computer that is not loopback, so the connection counts as remote.</summary>
    private static IPAddress OwnAddress() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(static card => card.OperationalStatus == OperationalStatus.Up)
        .SelectMany(static card => card.GetIPProperties().UnicastAddresses)
        .Select(static entry => entry.Address)
        .FirstOrDefault(static address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
        ?? throw new InvalidOperationException("These tests need a network address that is not loopback.");

    /// <summary>Signs certificates, and keeps its own in a file.</summary>
    private sealed class Authority : IDisposable
    {
        private readonly X509Certificate2 _root;

        public Authority()
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=Vela test authority", key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            _root = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-9), DateTimeOffset.UtcNow.AddDays(9));
            File = Path.GetTempFileName();
            System.IO.File.WriteAllText(File, _root.ExportCertificatePem());
        }

        public string File { get; }

        public void Dispose()
        {
            _root.Dispose();
            System.IO.File.Delete(File);
        }

        public X509Certificate2 Issue(string name, bool isExpired = false)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var certificate = Request(name, key)
                .Create(_root, DateTimeOffset.UtcNow.AddDays(-8), DateTimeOffset.UtcNow.AddDays(isExpired ? -1 : 8), RandomNumberGenerator.GetBytes(8));
            using var complete = certificate.CopyWithPrivateKey(key);
            return Usable(complete);
        }

        public static X509Certificate2 SelfSigned(string name)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var certificate = Request(name, key).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            return Usable(certificate);
        }

        private static CertificateRequest Request(string name, ECDsa key)
        {
            var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
            var names = new SubjectAlternativeNameBuilder();
            if (IPAddress.TryParse(name, out var address))
            {
                names.AddIpAddress(address);
            }
            else
            {
                names.AddDnsName(name);
            }

            request.CertificateExtensions.Add(names.Build());
            return request;
        }

        /// <summary>Windows does not serve TLS with a key that exists only in memory.</summary>
        private static X509Certificate2 Usable(X509Certificate2 certificate) =>
            X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }

    /// <summary>Answers the start of a connection, with TLS when it has a certificate.</summary>
    private sealed class TlsServer : IDisposable
    {
        private const int TlsRequest = 80877103;
        private const int GssRequest = 80877104;
        private readonly TcpListener _listener;
        private readonly X509Certificate2? _certificate;
        private readonly byte[] _answer;
        private int _logins;

        /// <param name="address">Where to listen.</param>
        /// <param name="certificate">The certificate, or null for a server without TLS.</param>
        /// <param name="answer">What a login receives. By default, an open connection.</param>
        public TlsServer(IPAddress address, X509Certificate2? certificate, byte[]? answer = null)
        {
            _certificate = certificate;
            _answer = answer
                ?? [(byte)'R', 0, 0, 0, 8, 0, 0, 0, 0, (byte)'S', 0, 0, 0, 24, .. "server_version\017.0\0"u8, (byte)'Z', 0, 0, 0, 5, (byte)'I'];
            _listener = new TcpListener(address, 0);
            _listener.Start();
            _ = AcceptAsync();
        }

        /// <summary>Gets how many clients sent the name of their user.</summary>
        public int Logins => Volatile.Read(ref _logins);

        public string Endpoint => _listener.LocalEndpoint.ToString()!;

        public string ConnectionString =>
            $"Host={Endpoint};Username=a;Password=hunter2;Database=a;Pooling=False;Timeout=5;Server Compatibility Mode=NoTypeLoading";

        public void Dispose()
        {
            _listener.Dispose();
            _certificate?.Dispose();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    _ = ServeAsync(await _listener.AcceptTcpClientAsync());
                }
            }
            catch (Exception exception) when (exception is ObjectDisposedException or SocketException)
            {
                // The test ended.
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using var connection = client;
            Stream stream = client.GetStream();
            try
            {
                while (await ReadStartAsync(stream) is var request and (TlsRequest or GssRequest))
                {
                    var isTls = request == TlsRequest && _certificate is not null;
                    await stream.WriteAsync((byte[])[(byte)(isTls ? 'S' : 'N')]);
                    if (isTls)
                    {
                        var secure = new SslStream(stream);
                        stream = secure;
                        await secure.AuthenticateAsServerAsync(_certificate!);
                    }
                }

                Interlocked.Increment(ref _logins);
                await stream.WriteAsync(_answer);
                await stream.ReadExactlyAsync(new byte[1]);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or AuthenticationException)
            {
                // The client left.
            }
            finally
            {
                await stream.DisposeAsync();
            }
        }

        private static async Task<int> ReadStartAsync(Stream stream)
        {
            var header = new byte[8];
            await stream.ReadExactlyAsync(header);
            await stream.ReadExactlyAsync(new byte[BinaryPrimitives.ReadInt32BigEndian(header) - 8]);
            return BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4));
        }
    }
}
