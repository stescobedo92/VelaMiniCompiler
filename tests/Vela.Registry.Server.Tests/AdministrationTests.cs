using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Vela.Registry.Server.Tests;

public sealed class AdministrationTests
{
    [Fact]
    public async Task ImportPublishesNewAndLegacyArchivesOnce()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var admin = await registry.SignInAdminAsync();
        using var ana = await registry.SignUpAsync("ana");
        var directory = Directory.CreateDirectory(Path.Combine(registry.Root, "archives", "nested")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(directory, "acme.a.1.0.0.vpkg"), TestArchive.Create("acme.a"));
        await File.WriteAllBytesAsync(Path.Combine(directory, "package.vlpkg"), TestArchive.Create("acme.old", withFileList: false));
        await File.WriteAllBytesAsync(Path.Combine(directory, "broken.vpkg"), [1, 2, 3]);
        await File.WriteAllTextAsync(Path.Combine(directory, "notes.txt"), "ignored");
        var output = new StringWriter();
        Assert.Equal(0, await RegistryCommands.ImportAsync(registry.Services, Path.Combine(registry.Root, "archives"), null, output));
        Assert.Contains("broken.vpkg", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("2 of 3", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, (await registry.VerifiedTargetsAsync()).Count);
        Assert.Equal("operator", (await registry.GetJsonAsync("api/v1/packages/acme.old")).GetProperty("owners")[0].GetString());

        await RegistryCommands.ImportAsync(registry.Services, Path.Combine(registry.Root, "archives"), "ana", output);
        Assert.Contains("0 of 3", output.ToString(), StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => RegistryCommands.ImportAsync(registry.Services, directory, "nobody", output));
        Assert.Empty(Directory.GetFileSystemEntries(registry.UploadsPath));
    }

    [Fact]
    public async Task AStartRemovesInterruptedUploadsButNotARunningImport()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        await registry.StopAsync();
        var (upload, import) = (Path.Combine(registry.UploadsPath, "0123456789abcdef"), Path.Combine(registry.UploadsPath, "import-0123456789abcdef"));
        foreach (var directory in new[] { upload, import })
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllBytesAsync(Path.Combine(directory, PackagePublisher.ArchiveFile), new byte[1000]);
        }

        await File.WriteAllTextAsync(Path.Combine(registry.UploadsPath, "aspnet.tmp"), "left by a crash");
        await registry.StartAsync();
        Assert.Equal([import], Directory.GetFileSystemEntries(registry.UploadsPath));
        registry.Clock.Advance(TimeSpan.FromDays(2));
        await registry.RestartAsync();
        Assert.Empty(Directory.GetFileSystemEntries(registry.UploadsPath));
    }

    [Fact]
    public async Task BackupRestoresEverythingButTheKeys()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        await registry.PublishAsync(key, "acme.demo");
        var backup = Path.Combine(registry.Root, "backup");
        await RegistryCommands.BackupAsync(registry.DataPath, backup, TextWriter.Null);
        await registry.PublishAsync(key, "acme.demo", "1.1.0");
        await RegistryCommands.BackupAsync(registry.DataPath, backup, TextWriter.Null);
        Assert.Empty(Directory.GetFiles(backup, "*.pem", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(backup, "*.tmp", SearchOption.AllDirectories));

        await registry.StopAsync();
        Directory.Delete(registry.DataPath, recursive: true);
        Directory.Move(backup, registry.DataPath);
        await registry.StartAsync();
        Assert.Equal(2, (await registry.VerifiedTargetsAsync()).Count);
        using var archive = await registry.Client.GetAsync("v3/packages/acme.demo/1.1.0/package.vlpkg");
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        Assert.Equal("ana", (await ana.GetJsonAsync("api/v1/auth/me")).GetProperty("handle").GetString());
        await registry.PublishAsync(key, "acme.demo", "1.2.0");
    }

    [Fact]
    public async Task BackupRefusesADirectoryWithoutARegistry()
    {
        var root = Directory.CreateTempSubdirectory("vela-backup-");
        try
        {
            var (data, backup) = (Path.Combine(root.FullName, "wrong"), Path.Combine(root.FullName, "backup"));
            Directory.CreateDirectory(data);
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => RegistryCommands.BackupAsync(data, backup, TextWriter.Null));
            Assert.Contains("Registry__DataPath", exception.Message, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFileSystemEntries(data));
            Assert.False(Directory.Exists(backup));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ResetPasswordEndsSessionsAndKeysAndCanRemoveTwoFactor()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        var (stolen, other) = (await ana.CreateKeyAsync(), await bea.CreateKeyAsync());
        await registry.Services.GetRequiredService<AccountService>().ResetPasswordAsync("ANA", "brand-new-password", disableTwoFactor: true, CancellationToken.None);
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await ana.GetAsync("api/v1/auth/me"));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await registry.PushAsync(TestArchive.Create(), stolen));
        await registry.PublishAsync(other, "acme.demo");
        await Browser.SucceedAsync(ana.PostAsync("api/v1/auth/login", new { login = "ana", password = "brand-new-password" }));
        Assert.Empty((await ana.GetJsonAsync("api/v1/account/api-keys")).EnumerateArray());
    }

    [Theory]
    [InlineData(2, "unknown")]
    [InlineData(2, "create-admin", "only-a-handle")]
    [InlineData(1, "init-trust")]
    [InlineData(1, "init-trust", "--out")]
    [InlineData(1, "renew-trust", "--dir", "does-not-exist")]
    [InlineData(0, "help")]
    public async Task CommandsReportWrongUsage(int exitCode, params string[] args)
    {
        var error = new StringWriter();
        Assert.Equal(exitCode, await RegistryCommands.RunAsync(args, TextReader.Null, new StringWriter(), error));
        Assert.Equal(exitCode != 0, error.ToString().Length != 0);
    }

    [Fact]
    public async Task TheConnectionOfTheProxyCanUseHttps()
    {
        var directory = Directory.CreateTempSubdirectory("vela-certificate-");
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var certificate = new CertificateRequest("CN=registry", key, HashAlgorithmName.SHA256)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            var (certificatePath, keyPath) = (Path.Combine(directory.FullName, "registry.pem"), Path.Combine(directory.FullName, "registry.key"));
            await File.WriteAllTextAsync(certificatePath, certificate.ExportCertificatePem());
            await File.WriteAllTextAsync(keyPath, key.ExportPkcs8PrivateKeyPem());
            await using var registry = await RegistryFixture.CreateAsync(
                ("Kestrel:Endpoints:Proxy:Url", "https://127.0.0.1:0"),
                ("Kestrel:Certificates:Default:Path", certificatePath),
                ("Kestrel:Certificates:Default:KeyPath", keyPath));
            var address = Assert.Single(registry.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
            using var handler = new HttpClientHandler();
            handler.ServerCertificateCustomValidationCallback = (_, received, _, _) => received?.Thumbprint == certificate.Thumbprint;
            using var client = new HttpClient(handler);
            using var response = await client.GetAsync(new Uri(new Uri(address), "health"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("PublicUrl", null)]
    [InlineData("PublicUrl", "packages.example.test")]
    [InlineData("PublicUrl", "http://packages.example.test")]
    [InlineData("PublicUrl", "https://user:secret@packages.example.test")]
    [InlineData("DataPath", null)]
    [InlineData("KeysPath", "")]
    [InlineData("Registration", "yes")]
    [InlineData("TrustedProxies", "caddy")]
    [InlineData("AllowedOrigins", "http://localhost:4200/app")]
    [InlineData("MaxPackageBytes", "0")]
    public async Task InvalidSettingsStopTheServer(string key, string? value)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        var original = key switch
        {
            "PublicUrl" => registry.Address.ToString(),
            "DataPath" => registry.DataPath,
            "KeysPath" => registry.KeysPath,
            _ => null
        };
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => registry.RestartAsync((key, value)));
        Assert.Contains(key, exception.Message, StringComparison.Ordinal);
        await registry.StartWithAsync(key, original);
    }
}
