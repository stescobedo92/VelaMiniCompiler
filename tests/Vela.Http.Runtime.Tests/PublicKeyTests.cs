using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Vela.Runtime;
using Xunit;

namespace Vela.Http.Runtime.Tests;

/// <summary>Checks the tokens that another program signs with RS256 or ES256, and the ones that an attacker writes.</summary>
public sealed class PublicKeyTests : IDisposable
{
    private const string Rs = "RS256";
    private const string Es = "ES256";
    private readonly RSA _rsa = RSA.Create(2048);
    private readonly ECDsa _ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose()
    {
        _rsa.Dispose();
        _ecdsa.Dispose();
    }

    [Theory]
    [InlineData(Rs, "r")]
    [InlineData(Rs, null)]
    [InlineData(Es, "e")]
    [InlineData(Es, null)]
    public async Task ATokenOfAnotherProgramIsAccepted(string algorithm, string? id)
    {
        await using var server = Create(Keys);
        using var client = Start(server);
        Assert.Equal((HttpStatusCode.OK, "ada"), await Get(client, "/x", Token(algorithm, id)));
        Assert.Equal(HttpStatusCode.OK, (await Get(client, "/accounting", Token(algorithm, id))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(client, "/accounting", Token(algorithm, id, role: "reader"))).Status);
    }

    [Fact]
    public async Task ATokenWithoutASignatureIsRefused()
    {
        await using var server = Create(Keys);
        using var client = Start(server);
        foreach (var id in new[] { "r", "e", null })
        {
            foreach (var algorithm in new[] { "none", "None", "", Rs, Es })
            {
                await IsRefused(client, Token(algorithm, id, static _ => []));
            }
        }

        var parts = Token(Rs, "r").Split('.');
        await IsRefused(client, parts[0] + "." + parts[1]);
        await IsRefused(client, Encode("""{"typ":"JWT","kid":"r"}""") + "." + parts[1] + "." + parts[2]);
    }

    [Fact]
    public async Task APublicKeyIsNeverTheSecretOfAnHmac()
    {
        await using var server = Create(Keys);
        using var client = Start(server);
        foreach (var (id, key) in new (string, AsymmetricAlgorithm)[] { ("r", _rsa), ("e", _ecdsa) })
        {
            var der = key.ExportSubjectPublicKeyInfo();
            var pem = key.ExportSubjectPublicKeyInfoPem();
            var line = Keys().Split('\n').Single(line => line.StartsWith(id + ":", StringComparison.Ordinal));
            foreach (var secret in new[] { der, Encoding.UTF8.GetBytes(pem), Encoding.UTF8.GetBytes(pem + "\n"),
                Encoding.UTF8.GetBytes(Convert.ToBase64String(der)), Encoding.UTF8.GetBytes(line), Encoding.UTF8.GetBytes(line[2..]) })
            {
                foreach (var name in new[] { id, null })
                {
                    await IsRefused(client, Token("HS256", name, data => HMACSHA256.HashData(secret, data)));
                    await IsRefused(client, Token(id == "r" ? Rs : Es, name, data => HMACSHA256.HashData(secret, data)));
                }
            }
        }
    }

    [Fact]
    public async Task AKeyAcceptsOnlyItsAlgorithm()
    {
        await using var server = Create(Keys);
        using var client = Start(server);
        foreach (var id in new[] { "r", null })
        {
            await IsRefused(client, Token("RS384", id, data => _rsa.SignData(data, HashAlgorithmName.SHA384, RSASignaturePadding.Pkcs1)));
            await IsRefused(client, Token("RS512", id, data => _rsa.SignData(data, HashAlgorithmName.SHA512, RSASignaturePadding.Pkcs1)));
            await IsRefused(client, Token("PS256", id, data => _rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)));
            await IsRefused(client, Token("rs256", id, SignRsa));
            await IsRefused(client, Token("http://www.w3.org/2001/04/xmldsig-more#rsa-sha256", id, SignRsa));
        }

        // The name of a key does not change the kind of its signatures.
        await IsRefused(client, Token(Es, "r", SignEcdsa));
        await IsRefused(client, Token(Rs, "e", SignRsa));
        await IsRefused(client, Token(Es, "r", SignRsa));
        await IsRefused(client, Token(Rs, "e", SignEcdsa));
        await IsRefused(client, Token("ES384", "e", data => _ecdsa.SignData(data, HashAlgorithmName.SHA384)));
    }

    [Theory]
    [InlineData(Rs, "r")]
    [InlineData(Es, "e")]
    public async Task AChangedTokenIsRefused(string algorithm, string id)
    {
        await using var server = Create(Keys);
        using var client = Start(server);
        var parts = Token(algorithm, id, role: "reader").Split('.');
        await IsRefused(client, $"{parts[0]}.{Token(algorithm, id).Split('.')[1]}.{parts[2]}");

        var signature = Base64Url.DecodeFromChars(parts[2]);
        foreach (var position in new[] { 0, signature.Length / 2, signature.Length - 1 })
        {
            byte[] changed = [.. signature];
            changed[position] ^= 1;
            await IsRefused(client, $"{parts[0]}.{parts[1]}.{Base64Url.EncodeToString(changed)}");
        }

        await IsRefused(client, $"{parts[0]}.{parts[1]}.{Base64Url.EncodeToString(signature.AsSpan(1))}");
        await IsRefused(client, $"{parts[0]}.{parts[1]}.{Base64Url.EncodeToString([.. signature, 0])}");
        await IsRefused(client, $"{parts[0]}.{parts[1]}.{Base64Url.EncodeToString(new byte[signature.Length])}");
        await IsRefused(client, Token(Es, "e", data => _ecdsa.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)));
        Assert.Equal(HttpStatusCode.OK, (await Get(client, "/x", string.Join('.', parts))).Status);
    }

    /// <summary>Without its first byte, a signature that starts with zero is the same number, and some systems accept it.</summary>
    [Theory]
    [InlineData(256, true)]
    [InlineData(255, false)]
    [InlineData(257, false)]
    [InlineData(0, false)]
    public void ASignatureHasTheLengthOfItsKey(int length, bool isAccepted) =>
        Assert.Equal(isAccepted, JwtKeys.Accepts(Rs, new RsaSecurityKey(_rsa), new JsonWebToken(Token(Rs, "r", _ => new byte[length]))));

    [Theory]
    [InlineData(Rs, "r")]
    [InlineData(Es, "e")]
    public async Task ACriticalHeaderIsRefused(string algorithm, string id)
    {
        await using var server = Create(Keys);
        using var client = Start(server);
        await IsRefused(client, Token(algorithm, id, header: ",\"crit\":[\"b64\"],\"b64\":false"));
        await IsRefused(client, Token(algorithm, id, header: ",\"crit\":[]"));
        Assert.Equal(HttpStatusCode.OK, (await Get(client, "/x", Token(algorithm, id, header: ",\"other\":1"))).Status);
    }

    [Fact]
    public async Task AnotherKeyIsRefused()
    {
        await using var server = Create(Keys);
        using var client = Start(server);
        using var rsa = RSA.Create(2048);
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        foreach (var id in new[] { "r", "e", "other", null })
        {
            await IsRefused(client, Token(Rs, id, data => rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)));
            await IsRefused(client, Token(Es, id, data => ecdsa.SignData(data, HashAlgorithmName.SHA256)));
        }

        // The key is correct, but the token says that it is another one.
        await IsRefused(client, Token(Rs, "other"));

        // The token brings its own key, which nobody gave to the server.
        var parameters = rsa.ExportParameters(false);
        var jwk = $$$"""{"alg":"RS256","jwk":{"kty":"RSA","n":"{{{Base64Url.EncodeToString(parameters.Modulus)}}}","e":"{{{Base64Url.EncodeToString(parameters.Exponent)}}}"}}""";
        var body = Encode(jwk) + "." + Token(Rs, "r").Split('.')[1];
        await IsRefused(client, body + "." + Base64Url.EncodeToString(rsa.SignData(Encoding.ASCII.GetBytes(body), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)));
    }

    [Theory]
    [InlineData(Rs, "r")]
    [InlineData(Es, "e")]
    public async Task ATokenIsForThisServerAndThisMoment(string algorithm, string id)
    {
        await using var server = Create(Keys);
        using var client = Start(server);
        await IsRefused(client, Token(algorithm, id, minutes: -5));
        await IsRefused(client, Token(algorithm, id, minutes: null));
        await IsRefused(client, Token(algorithm, id, issuer: "other"));
        await IsRefused(client, Token(algorithm, id, audience: "other"));
        await IsRefused(client, Token(algorithm, id, notBefore: 5));
        Assert.Equal(HttpStatusCode.OK, (await Get(client, "/x", Token(algorithm, id, notBefore: -5))).Status);
    }

    [Fact]
    public async Task PublicKeysAreReplacedWithoutARestart()
    {
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (keys, clock) = (Line("r", Rs, _rsa), new Clock());
        await using var server = Create(() => keys, clock);
        using var client = Start(server);
        string Next() => Token(Es, "n", data => next.SignData(data, HashAlgorithmName.SHA256));
        Assert.Equal(HttpStatusCode.OK, (await Get(client, "/x", Token(Rs, "r"))).Status);
        await IsRefused(client, Next());

        // The issuer changes from RS256 to ES256. Both keys work until somebody removes the first one.
        keys = Line("n", Es, next) + "\n" + keys;
        clock.Advance(JwtKeys.Refresh);
        Assert.Equal(HttpStatusCode.OK, (await Get(client, "/x", Next())).Status);
        Assert.Equal(HttpStatusCode.OK, (await Get(client, "/x", Token(Rs, "r"))).Status);

        // A mistake in another line does not bring back a removed key, and keeps the others.
        keys = Line("n", Es, next) + "\nr2:RS256:private-text";
        clock.Advance(JwtKeys.Refresh);
        await IsRefused(client, Token(Rs, "r"));
        Assert.Equal(HttpStatusCode.OK, (await Get(client, "/x", Next())).Status);

        // The name stays and the key changes.
        keys = Line("n", Es, _ecdsa);
        clock.Advance(JwtKeys.Refresh);
        await IsRefused(client, Next());
        Assert.Equal(HttpStatusCode.OK, (await Get(client, "/x", Token(Es, "n", SignEcdsa))).Status);
    }

    [Fact]
    public void AnUnchangedKeyIsTheSameObject()
    {
        var (keys, clock) = (Keys(), new Clock());
        var read = new JwtKeys(() => keys, static _ => { }, clock, arePublic: true);
        var (rsa, ecdsa) = (Assert.Single(read.Find("r")), Assert.Single(read.Find("e")));
        clock.Advance(JwtKeys.Refresh);
        keys = string.Join('\n', keys.Split('\n').Reverse());
        Assert.Same(rsa, Assert.Single(read.Find("r")));
        Assert.Same(ecdsa, Assert.Single(read.Find("e")));
    }

    [Fact]
    public async Task ManyRequestsCheckTheSameKeysAtOnce()
    {
        var clock = new Clock();
        await using var server = Create(Keys, clock);
        using var client = Start(server);
        var valid = new[] { Token(Rs, "r"), Token(Es, "e") };
        var changed = Array.ConvertAll(valid, static token => token[..^8] + (token[^8] == 'A' ? 'B' : 'A') + token[^7..]);
        await Parallel.ForAsync(0, 2_000, new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (call, _) =>
        {
            if (call % 50 == 0)
            {
                clock.Advance(JwtKeys.Refresh);
            }

            var isValid = call % 4 < 2;
            var response = await Get(client, "/x", (isValid ? valid : changed)[call % 2]);
            Assert.Equal(isValid ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, response.Status);
        });
    }

    [Fact]
    public async Task AServerWithPublicKeysCannotGiveTokens()
    {
        await using var server = Create(Keys);
        var error = Assert.Throws<VelaNetworkException>(() => server.IssueToken("ada", new VelaVector<string>([]), 5));
        Assert.Contains("only has public keys", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidPublicKeysStopTheProgramWithoutShowingThem()
    {
        using var small = RSA.Create(1024);
        byte[] Modulus(int bytes) => [0xC1, .. RandomNumberGenerator.GetBytes(bytes - 2), 1];
        using var large = RSA.Create(new RSAParameters { Modulus = Modulus(640), Exponent = [1, 0, 1] });
        using var slow = RSA.Create(new RSAParameters { Modulus = Modulus(256), Exponent = [1, 0, 0, 0, 1] });
        using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var exchange = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);
        var valid = Line("k", Es, _ecdsa);
        var der = _ecdsa.ExportSubjectPublicKeyInfo();

        // A curve that no system knows, which .NET reports in another way than an invalid key.
        byte[] unknown = [.. der];
        unknown[der.AsSpan().IndexOf(new byte[] { 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07 }) + 7] = 0x63;
        foreach (var (keys, reason) in new[]
        {
            ("", "are empty"),
            ("\n \n", "are empty"),
            ("k:" + Convert.ToBase64String(der), "algorithm"),
            ("k:HS256:" + Convert.ToBase64String(der), "algorithm"),
            ("k:none:" + Convert.ToBase64String(der), "algorithm"),
            ("k:es256:" + Convert.ToBase64String(der), "algorithm"),
            ("k:" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), "algorithm"),
            ("k:ES256:", "P-256"),
            ("k:ES256:not base64!", "P-256"),
            ("k:ES256:" + Convert.ToBase64String([.. der, 0]), "P-256"),
            ("k:ES256:" + Convert.ToBase64String(new byte[4096]), "P-256"),
            ("k:ES256:" + Convert.ToBase64String(_ecdsa.ExportPkcs8PrivateKey()), "P-256"),
            ("k:ES256:" + Convert.ToBase64String(_ecdsa.ExportECPrivateKey()), "P-256"),
            ("k:RS256:" + Convert.ToBase64String(_rsa.ExportPkcs8PrivateKey()), "RSA public key"),
            ("k:RS256:" + Convert.ToBase64String(_rsa.ExportRSAPrivateKey()), "RSA public key"),
            (Line("k", Es, _rsa), "P-256"),
            (Line("k", Rs, _ecdsa), "RSA public key"),
            (Line("k", Rs, small), "RSA public key"),
            (Line("k", Rs, large), "RSA public key"),
            (Line("k", Rs, slow), "RSA public key"),
            ("k:ES256:" + Convert.ToBase64String(unknown), "P-256"),
            (Line("k", Es, curve), "P-256"),
            (Line("k", Es, exchange), "P-256"),
            (valid + "\n" + valid, "repeats an id"),
            (_ecdsa.ExportSubjectPublicKeyInfoPem(), "id:algorithm:key"),
            (string.Join('\n', Enumerable.Range(0, 17).Select(number => Line("k" + number, Es, _ecdsa))), "up to 16")
        })
        {
            await using var server = HttpServer.Create("127.0.0.1", 0);
            var error = Assert.Throws<VelaNetworkException>(() => server.UseJwtPublicKeys("issuer", "api", () => keys));
            Assert.Contains(reason, error.Message, StringComparison.Ordinal);
            var secret = keys.Split(':')[^1].Trim();
            Assert.False(secret.Length > 8 && error.Message.Contains(secret[..8], StringComparison.Ordinal), error.Message);
        }
    }

    [Fact]
    public async Task APublicKeyIsNotTheSecretOfAServerThatSigns()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        using var large = RSA.Create(new RSAParameters { Modulus = [0xC1, .. RandomNumberGenerator.GetBytes(1022), 1], Exponent = [1, 0, 1] });
        foreach (var (label, key) in new (string, AsymmetricAlgorithm)[] { (Rs, _rsa), (Es, _ecdsa), (Rs, large) })
        {
            var text = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
            var pem = key.ExportSubjectPublicKeyInfoPem();
            foreach (var secret in new[] { text, $"{label}:{text}", $"{label} : {text}", $"{label.ToLowerInvariant()}:{text}", pem.ReplaceLineEndings("") })
            {
                foreach (var use in new Action[] { () => server.UseJwtKeys("issuer", "api", () => "k:" + secret), () => server.UseJwt("issuer", "api", secret) })
                {
                    var error = Assert.Throws<VelaNetworkException>(use);
                    Assert.Contains("use_jwt_public_keys", error.Message, StringComparison.Ordinal);
                    Assert.DoesNotContain(text[..16], error.Message, StringComparison.Ordinal);
                }
            }

            Assert.Throws<VelaNetworkException>(() => server.UseJwt("issuer", "api", pem));
            Assert.Throws<VelaNetworkException>(() => server.UseJwt("issuer", "api", "k:" + label + ":" + text));
        }

        var now = DateTimeOffset.UtcNow;
        using var certificate = new CertificateRequest("CN=login", _ecdsa, HashAlgorithmName.SHA256).CreateSelfSigned(now, now.AddDays(1));
        Assert.Throws<VelaNetworkException>(() => server.UseJwt("issuer", "api", certificate.ExportCertificatePem()));

        // A secret can still be any other text, also one that starts like a key.
        foreach (var secret in new[] { Convert.ToBase64String([0x30, .. RandomNumberGenerator.GetBytes(47)]), "RS256:" + new string('x', 32), new string('ñ', 16) })
        {
            server.UseJwt("issuer", "api", secret);
            server.UseJwtKeys("issuer", "api", () => "k:" + secret);
        }
    }

    [Fact]
    public async Task AServerWithSecretsAcceptsOnlyHs256()
    {
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.UseJwtKeys("issuer", "api", () => "k:" + secret);
        server.Route("GET", "/x", static request => VelaHttpResults.Response(200, request.Subject));
        using var client = Start(server);
        var key = Encoding.UTF8.GetBytes(secret);
        Assert.Equal(HttpStatusCode.OK, (await Get(client, "/x", Token("HS256", "k", data => HMACSHA256.HashData(key, data)))).Status);
        await IsRefused(client, Token("HS384", "k", data => HMACSHA384.HashData(key, data)));
        await IsRefused(client, Token("HS512", "k", data => HMACSHA512.HashData(key, data)));
        await IsRefused(client, Token("none", "k", static _ => []));
        await IsRefused(client, Token(Rs, "k", SignRsa));
        await IsRefused(client, Token(Es, "k", SignEcdsa));
    }

    private static HttpServer Create(Func<string> keys, TimeProvider? clock = null)
    {
        var server = HttpServer.Create("127.0.0.1", 0, clock ?? TimeProvider.System);
        server.UseJwtPublicKeys("issuer", "api", keys);
        server.Route("GET", "/x", static request => VelaHttpResults.Response(200, request.Subject));
        server.Route("GET", "/accounting", static request => VelaHttpResults.Response(200, "{}"), VelaRouteAccess.For("accountant"));
        return server;
    }

    private static HttpClient Start(HttpServer server) => new() { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}") };

    private static async Task<(HttpStatusCode Status, string Body)> Get(HttpClient client, string path, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task IsRefused(HttpClient client, string token) =>
        Assert.True((await Get(client, "/x", token)).Status == HttpStatusCode.Unauthorized, "The server accepted " + token);

    private static string Line(string id, string algorithm, AsymmetricAlgorithm key) =>
        $"{id}:{algorithm}:{Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())}";

    private string Keys() => Line("r", Rs, _rsa) + "\n" + Line("e", Es, _ecdsa);

    private byte[] SignRsa(byte[] data) => _rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

    private byte[] SignEcdsa(byte[] data) => _ecdsa.SignData(data, HashAlgorithmName.SHA256);

    private static string Encode(string text) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text));

    /// <summary>Writes a token by hand, because a library refuses to write most of the ones that an attacker sends.</summary>
    private string Token(string algorithm, string? id, Func<byte[], byte[]>? sign = null, string role = "accountant", int? minutes = 5,
        string issuer = "issuer", string audience = "api", int notBefore = 0, string header = "")
    {
        var now = DateTimeOffset.UtcNow;
        var expiry = minutes is { } value ? $",\"exp\":{now.AddMinutes(value).ToUnixTimeSeconds()}" : "";
        var name = id is null ? "" : $",\"kid\":\"{id}\"";
        var text = Encode($$"""{"typ":"JWT","alg":"{{algorithm}}"{{name}}{{header}}}""") + "."
            + Encode($$"""{"iss":"{{issuer}}","aud":"{{audience}}","sub":"ada","role":["{{role}}"],"nbf":{{now.AddMinutes(notBefore).ToUnixTimeSeconds()}}{{expiry}}}""");
        sign ??= algorithm == Es ? SignEcdsa : SignRsa;
        return text + "." + Base64Url.EncodeToString(sign(Encoding.ASCII.GetBytes(text)));
    }

    private sealed class Clock : TimeProvider
    {
        private long _now = 1;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Volatile.Read(ref _now);

        public void Advance(TimeSpan time) => Interlocked.Add(ref _now, time.Ticks);
    }
}
