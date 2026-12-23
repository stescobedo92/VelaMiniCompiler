using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>Passwords, encryption, digests and secrets, with the published vectors where they exist.</summary>
public sealed partial class SecurityTests : IDisposable
{
    private const string Line = "core.vela:3:5";
    private static readonly byte[] Counter = [.. Enumerable.Range(0, 32).Select(static value => (byte)value)];
    private static readonly VelaCryptoKey Key = VelaCryptoKey.FromBase64(Convert.ToBase64String(Counter), Line);
    private readonly string _folder = Directory.CreateTempSubdirectory("vela-security-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    // RFC 7914, section 11. The function keeps the first 32 bytes.
    [InlineData("passwd", "salt", 1, "55ac046e56e3089fec1691c22544b605f94185216dde0465e68b9d57c20dacbc")]
    [InlineData("Password", "NaCl", 80000, "4ddcd8f60b98be21830cee5ef22701f9641a4418d04c0414aeff08876b34ab56")]
    public void PasswordsUsePbkdf2WithSha256(string password, string salt, int iterations, string expected)
    {
        var stored = VelaPasswords.Hash(password, Encoding.ASCII.GetBytes(salt), iterations, Line);

        Assert.Equal(expected, Convert.ToHexStringLower(Convert.FromBase64String(stored.Split('$')[^1] + "=")));
    }

    [Fact]
    public void TheTextOfAPasswordNeverChangesItsFormat()
    {
        // Python and Node.js gave the same hash for this password and this salt.
        const string Stored = "$pbkdf2-sha256$i=600000$AAECAwQFBgcICQoLDA0ODw$x0dmzUaIIwCEaJAO++5p8k7nJpFfZkxqmH0G7O9q6ZQ";

        Assert.Equal(Stored, VelaPasswords.Hash("contraseña segura", Counter.AsSpan(0, 16), VelaPasswords.Iterations, Line));
        Assert.Equal(new VelaPasswordCheck(true, false), VelaPasswords.Verify("contraseña segura", Stored, Line));
        Assert.Equal(default, VelaPasswords.Verify("contrasena segura", Stored, Line));
        Assert.Equal(default, VelaPasswords.Verify("", Stored, Line));
    }

    [Fact]
    public void ANewPasswordHasItsOwnSaltAndTheCurrentCost()
    {
        var first = VelaPasswords.Hash("a", Line);

        Assert.StartsWith("$pbkdf2-sha256$i=600000$", first, StringComparison.Ordinal);
        Assert.Equal(90, first.Length);
        Assert.NotEqual(first, VelaPasswords.Hash("a", Line));
        Assert.Equal("PasswordCheck(valid: true, needs_rehash: false)", VelaPasswords.Verify("a", first, Line).ToString());
    }

    [Fact]
    public void ACheaperPasswordIsValidAndAsksForANewText()
    {
        const string Stored = "$pbkdf2-sha256$i=1000$AAECAwQFBgcICQoLDA0ODw$sUxl1AoTx6LuGlTOs2cIC97Wd+4vHdBuUlexfg3Rpgs";

        Assert.Equal(new VelaPasswordCheck(true, true), VelaPasswords.Verify("contraseña segura", Stored, Line));
        Assert.Equal(default, VelaPasswords.Verify("other", Stored, Line));
    }

    [Theory]
    [InlineData("")]
    [InlineData("password")]
    [InlineData("$")]
    [InlineData("$pbkdf2-sha256$")]
    [InlineData("$pbkdf2-sha256$i=$AAECAwQFBgcICQoLDA0ODw$sUxl1AoTx6LuGlTOs2cIC97Wd+4vHdBuUlexfg3Rpgs")]
    [InlineData("$pbkdf2-sha256$i=0$AAECAwQFBgcICQoLDA0ODw$sUxl1AoTx6LuGlTOs2cIC97Wd+4vHdBuUlexfg3Rpgs")]
    [InlineData("$pbkdf2-sha256$i=-1$AAECAwQFBgcICQoLDA0ODw$sUxl1AoTx6LuGlTOs2cIC97Wd+4vHdBuUlexfg3Rpgs")]
    [InlineData("$pbkdf2-sha256$i=1000$sUxl1AoTx6LuGlTOs2cIC97Wd+4vHdBuUlexfg3Rpgs")]
    [InlineData("$pbkdf2-sha256$i=1000$AAECAwQFBgcICQoLDA0ODw$")]
    [InlineData("$pbkdf2-sha256$i=1000$AAECAwQFBgcICQoLDA0ODw$sUxl")]
    [InlineData("$pbkdf2-sha256$i=1000$AAECAwQFBgcICQoLDA0ODw$sUxl1AoTx6LuGlTOs2cIC97Wd+4vHdBuUlexfg3Rpg")]
    [InlineData("$pbkdf2-sha256$i=1000$AAECAwQFBgcICQoLDA0ODw$sUxl1AoTx6LuGlTOs2cIC97Wd+4vHdBuUlexfg3Rpgs$")]
    [InlineData("$pbkdf2-sha256$i=1000$AAECAwQF$sUxl1AoTx6LuGlTOs2cIC97Wd+4vHdBuUlexfg3Rpgs")]
    [InlineData("$pbkdf2-sha256$i=1000$ñAECAwQFBgcICQoLDA0ODw$sUxl1AoTx6LuGlTOs2cIC97Wd+4vHdBuUlexfg3Rpgs")]
    [InlineData("$argon2id$v=19$m=19456,t=2,p=1$AAECAwQFBgcICQoLDA0ODw$sUxl1AoTx6LuGlTOs2cIC97Wd+4vHdBuUlexfg3Rpgs")]
    public void ADamagedTextIsNotValid(string stored)
    {
        Assert.Equal(default, VelaPasswords.Verify("contraseña segura", stored, Line));
        Assert.Equal(default, VelaPasswords.Verify("", stored, Line));
    }

    [Theory]
    [InlineData("6000001")]
    [InlineData("2147483647")]
    [InlineData("99999999999999999999")]
    public void AHostileCostIsNotComputed(string iterations)
    {
        var clock = Stopwatch.StartNew();
        var stored = $"$pbkdf2-sha256$i={iterations}$AAECAwQFBgcICQoLDA0ODw$sUxl1AoTx6LuGlTOs2cIC97Wd+4vHdBuUlexfg3Rpgs";

        Assert.Equal(default, VelaPasswords.Verify("contraseña segura", stored, Line));
        Assert.True(clock.ElapsedMilliseconds < 500, "The text of a stranger decided the cost.");
    }

    [Fact]
    public void AFailureNeverContainsThePassword()
    {
        var failure = Assert.Throws<VelaFormatException>(() => VelaPasswords.Hash("hunter2\ud800", Line));

        Assert.Equal($"The text is not valid Unicode. ({Line})", failure.Message);
        Assert.Null(failure.InnerException);
    }

    [Fact]
    public void TheEncryptedFormatNeverChanges()
    {
        // Python and Node.js gave the same bytes: version, nonce, AES-256-GCM and tag, with 01 and the context as additional data.
        const string Sealed = "AaChoqOkpaanqKmqq6d2HQ01qmXeQley4yeYQnL7Z5Wywcr5jTefNV5r7deK";
        var plain = Encoding.UTF8.GetBytes("Ana paga 250 €");
        var output = new byte[plain.Length + 29];

        VelaCrypto.Seal(Key, [0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xAB], plain, "orders.card", output, isSupported: true, Line);

        Assert.Equal("01a0a1a2a3a4a5a6a7a8a9aaaba7761d0d35aa65de4257b2e327984272fb6795b2c1caf98d379f355e6bedd78a", Convert.ToHexStringLower(output));
        Assert.Equal(Sealed, VelaBytes.ToBase64Url(output));
        Assert.Equal(Option.Some("Ana paga 250 €"), VelaCrypto.Decrypt(Key, Sealed, "orders.card", Line));
        Assert.Equal(plain, VelaCrypto.DecryptBytes(Key, output, "orders.card", Line).Value.ToArray());
        Assert.Equal(Option.Some(""), VelaCrypto.Decrypt(Key, VelaBytes.ToBase64Url(Convert.FromHexString("01a0a1a2a3a4a5a6a7a8a9aaabaab70c9d092f9006fea72c9c4e4eaff4")), "", Line));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(483)]
    [InlineData(484)]
    [InlineData(100_000)]
    public void EveryLengthComesBack(int length)
    {
        var text = string.Concat(Enumerable.Repeat("ñ漢😀a", (length / 4) + 1)).Substring(0, length).TrimEnd('\ud83d');
        var context = new string('ü', length % 500);

        var first = VelaCrypto.Encrypt(Key, text, context, Line);

        Assert.NotEqual(first, VelaCrypto.Encrypt(Key, text, context, Line));
        Assert.Matches("^[A-Za-z0-9_-]+$", first);
        Assert.Equal(Option.Some(text), VelaCrypto.Decrypt(Key, first, context, Line));
        var data = Encoding.UTF8.GetBytes(text);
        Assert.Equal(data, VelaCrypto.DecryptBytes(Key, VelaCrypto.EncryptBytes(Key, data, context, Line), context, Line).Value.ToArray());
    }

    [Fact]
    public void AnyChangeClosesTheText()
    {
        var bytes = VelaCrypto.EncryptBytes(Key, "secret"u8.ToArray(), "a", Line).ToArray();
        for (var index = 0; index < bytes.Length; index++)
        {
            var changed = (byte[])bytes.Clone();
            changed[index] ^= 1;
            Assert.True(VelaCrypto.DecryptBytes(Key, changed, "a", Line).IsNone);
            Assert.True(VelaCrypto.Decrypt(Key, VelaBytes.ToBase64Url(changed), "a", Line).IsNone);
        }

        for (var length = 0; length < bytes.Length; length++)
        {
            Assert.True(VelaCrypto.DecryptBytes(Key, bytes.AsMemory(0, length), "a", Line).IsNone);
        }

        var text = VelaBytes.ToBase64Url(bytes);
        Assert.True(VelaCrypto.Decrypt(Key, text, "A", Line).IsNone);
        Assert.True(VelaCrypto.Decrypt(Key, text, "", Line).IsNone);
        Assert.True(VelaCrypto.Decrypt(VelaCryptoKey.Create(), text, "a", Line).IsNone);
        Assert.True(VelaCrypto.Decrypt(Key, "", "a", Line).IsNone);
        Assert.True(VelaCrypto.Decrypt(Key, "not base64 ñ", "a", Line).IsNone);
        Assert.True(VelaCrypto.Decrypt(Key, VelaBytes.ToBase64Url(VelaCrypto.EncryptBytes(Key, new byte[] { 0xFF }, "a", Line)), "a", Line).IsNone);
        Assert.Equal(Option.Some("secret"), VelaCrypto.Decrypt(Key, text, "a", Line));
    }

    [Fact]
    public void ASystemWithoutAesGcmSaysIt()
    {
        var output = new byte[29];
        VelaRuntimeException[] failures =
        [
            Assert.Throws<VelaIoException>(() => VelaCrypto.Seal(Key, new byte[12], [], "", output, isSupported: false, Line)),
            Assert.Throws<VelaIoException>(() => VelaCrypto.Open(Key, output, "", [], isSupported: false, Line))
        ];

        Assert.All(failures, static failure =>
            Assert.Equal($"This system has no AES-GCM, so this program cannot encrypt or decrypt here. ({Line})", failure.Message));
    }

    [Theory]
    [InlineData("")]
    [InlineData("hunter2")]
    [InlineData("AAECAwQFBgcICQoLDA0ODw==")]
    [InlineData("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8gIQ==")]
    public void AWrongKeyFailsWithoutShowingIt(string text)
    {
        var failure = Assert.Throws<VelaFormatException>(() => VelaCryptoKey.FromBase64(text, Line));

        Assert.Equal($"A key is the Base64 text of 32 bytes, such as the one that crypto.key_to_base64 gives. ({Line})", failure.Message);
        Assert.Null(failure.InnerException);
    }

    [Fact]
    public void AKeyHidesItsValue()
    {
        var other = VelaCryptoKey.Create();

        Assert.Equal("CryptoKey(***)", $"{other}");
        Assert.NotEqual(Key, other);
        Assert.Equal(other, VelaCryptoKey.FromBase64(other.ToBase64(), Line));
        Assert.Empty(typeof(VelaCryptoKey).GetProperties());
    }

    [Theory]
    // RFC 4231, test cases 1, 2, 3 and 6.
    [InlineData("0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b", "4869205468657265", "b0344c61d8db38535ca8afceaf0bf12b881dc200c9833da726e9376c2e32cff7")]
    [InlineData("4a656665", "7768617420646f2079612077616e7420666f72206e6f7468696e673f", "5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd", "773ea91e36800e46854db8ebd09181a72959098b3ef8c122d9635514ced565fe")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "54657374205573696e67204c6172676572205468616e20426c6f636b2d53697a65204b6579202d2048617368204b6579204669727374", "60e431591ee0b67f0d8a26aacbf5b77f8e0bc6213728c5140546040f0ee37f54")]
    public void ASignatureIsComparedInEitherCase(string key, string body, string expected)
    {
        ReadOnlyMemory<byte> secret = Convert.FromHexString(key);
        ReadOnlyMemory<byte> data = Convert.FromHexString(body);

        Assert.Equal(expected, Convert.ToHexStringLower(VelaCrypto.HmacSha256Bytes(secret, data).Span));
        Assert.True(VelaCrypto.VerifyHmacSha256(secret, data, expected, Line));
        Assert.True(VelaCrypto.VerifyHmacSha256(secret, data, expected.ToUpperInvariant(), Line));
        Assert.False(VelaCrypto.VerifyHmacSha256(secret, data, (expected[0] == '0' ? '1' : '0') + expected[1..], Line));
        Assert.False(VelaCrypto.VerifyHmacSha256(secret, data, expected[..^2], Line));
        Assert.False(VelaCrypto.VerifyHmacSha256(secret, data, expected + "00", Line));
        Assert.False(VelaCrypto.VerifyHmacSha256(secret, data, expected[..^1] + "g", Line));
        Assert.False(VelaCrypto.VerifyHmacSha256(secret, data, "", Line));
    }

    [Fact]
    public void ASignatureNeedsAKey()
    {
        var signature = Convert.ToHexString(VelaCrypto.HmacSha256Bytes(default, default).Span);

        Assert.Equal($"The key of a signature cannot be empty. ({Line})",
            Assert.Throws<VelaFormatException>(() => VelaCrypto.VerifyHmacSha256(default, default, signature, Line)).Message);
    }

    [Fact]
    public void DigestsOfBytesFollowTheStandard()
    {
        // FIPS 180-4, the message "abc".
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", Convert.ToHexStringLower(VelaCrypto.Sha256Bytes("abc"u8.ToArray()).Span));
        Assert.Equal("ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f",
            Convert.ToHexStringLower(VelaCrypto.Sha512Bytes("abc"u8.ToArray()).Span));
    }

    [Fact]
    public void RandomValuesHaveTheirSize()
    {
        var token = VelaCrypto.RandomToken();

        Assert.Matches("^[A-Za-z0-9_-]{43}$", token);
        Assert.NotEqual(token, VelaCrypto.RandomToken());
        Assert.Equal(32, VelaBytes.FromBase64Url(token).Value.Length);
        Assert.Equal(16, VelaCrypto.RandomBytes(16, Line).Length);
        Assert.Throws<VelaFormatException>(() => VelaCrypto.RandomBytes(0, Line));
        Assert.Throws<VelaFormatException>(() => VelaCrypto.RandomBytes(1_048_577, Line));
    }

    [Fact]
    public void ASecretHidesItsValue()
    {
        var secret = new VelaSecret("hunter2");
        var json = VelaJson.Serialize(new Login("ana", secret), LoginContext.Default, Line);

        Assert.Equal("*** ***", $"{secret} {Option.Some(secret).Value}");
        Assert.DoesNotContain("hunter2", new Login("ana", secret).ToString(), StringComparison.Ordinal);
        Assert.Equal("""{"user":"ana","password":"***"}""", json);
        Assert.Empty(typeof(VelaSecret).GetProperties());
        Assert.Equal(secret.GetHashCode(), new VelaSecret("other").GetHashCode());
        Assert.Equal("hunter2", secret.Reveal());
        Assert.Equal("hunter2"u8.ToArray(), secret.Bytes(Line).ToArray());
        Assert.Equal(secret, new VelaSecret("hunter2"));
        Assert.NotEqual(secret, new VelaSecret("hunter3"));
        Assert.Null(Assert.Throws<VelaFormatException>(() => new VelaSecret("a\ud800").Bytes(Line)).InnerException);
    }

    [Fact]
    public void ARequestCanContainASecret()
    {
        static bool IsValid(Login login) => login.password is not null;

        Assert.Equal("hunter2", VelaJson.Deserialize<Login>("""{"user":"ana","password":"hunter2"}""", LoginContext.Default, IsValid).Value.password.Reveal());
        Assert.True(VelaJson.Deserialize<Login>("""{"user":"ana","password":7}""", LoginContext.Default, IsValid).IsNone);
        Assert.True(VelaJson.Deserialize<Login>("""{"user":"ana","password":null}""", LoginContext.Default, IsValid).IsNone);
    }

    [Fact]
    public void AMissingSecretFailsWithItsName()
    {
        const string Name = "VELA_TEST_SECRET_OF_THE_ENVIRONMENT";
        Environment.SetEnvironmentVariable(Name, null);
        Assert.Equal($"The secret '{Name}' is missing. Set this environment variable to its value. ({Line})",
            Assert.Throws<VelaIoException>(() => VelaSecret.FromEnvironment(Name, Line)).Message);
        Assert.Throws<VelaIoException>(() => VelaSecret.FromEnvironment("", Line));
        Assert.Throws<VelaIoException>(() => VelaSecret.FromEnvironment("A=B", Line));
        Environment.SetEnvironmentVariable(Name, "hunter2 ");
        try
        {
            Assert.Equal("hunter2 ", VelaSecret.FromEnvironment(Name, Line).Reveal());
        }
        finally
        {
            Environment.SetEnvironmentVariable(Name, null);
        }
    }

    [Theory]
    [InlineData("hunter2", "hunter2")]
    [InlineData("hunter2\n", "hunter2")]
    [InlineData("hunter2\r\n", "hunter2")]
    [InlineData("\uFEFFhunter2\n\n", "hunter2\n")]
    [InlineData(" ñ ", " ñ ")]
    public void ASecretFileLosesOneLineBreak(string content, string expected)
    {
        var path = Path.Combine(_folder, "secret");
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(content));

        Assert.Equal(expected, VelaSecret.FromFile(path, Line).Reveal());
    }

    [Fact]
    public void ASecretFileMustHaveASecret()
    {
        string Fail(byte[] content)
        {
            var path = Path.Combine(_folder, "wrong");
            File.WriteAllBytes(path, content);
            var failure = Assert.Throws<VelaIoException>(() => VelaSecret.FromFile(path, Line));
            Assert.Null(failure.InnerException);
            return failure.Message.Replace(path, "wrong", StringComparison.Ordinal);
        }

        Assert.Equal($"The secret file 'wrong' is empty. ({Line})", Fail([]));
        Assert.Equal($"The secret file 'wrong' is empty. ({Line})", Fail("\r\n"u8.ToArray()));
        Assert.Equal($"The secret file 'wrong' is not UTF-8 text. ({Line})", Fail([(byte)'a', 0xFF]));
        Assert.Equal($"The secret file 'wrong' is larger than 1 MiB. ({Line})", Fail(new byte[(1024 * 1024) + 1]));
        Assert.Throws<VelaIoException>(() => VelaSecret.FromFile(Path.Combine(_folder, "missing"), Line));
        Assert.Throws<VelaIoException>(() => VelaSecret.FromFile("", Line));
        Assert.Throws<VelaIoException>(() => VelaSecret.FromFile(_folder, Line));
    }

    internal sealed record Login(string user, VelaSecret password);

    [JsonSourceGenerationOptions(UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
    [JsonSerializable(typeof(Login))]
    internal sealed partial class LoginContext : JsonSerializerContext;
}
