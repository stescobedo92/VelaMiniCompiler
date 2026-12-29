using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Vela.Registry.Server.Tests;

public sealed class RemovalTests
{
    [Fact]
    public async Task ARemovedVersionDisappearsAndItsNumberStaysTaken()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var admin = await registry.SignInAdminAsync();
        var key = await ana.CreateKeyAsync();
        var malicious = TestArchive.Create("acme.demo", "1.1.0-RC.1", "readme = \"README.md\"", "other = \"1.0.0\"", files: ("README.md", "text"u8.ToArray()));
        await registry.PublishAsync(key, "acme.demo");
        await Browser.SucceedAsync(registry.PushAsync(malicious, key));
        await Browser.SucceedAsync(registry.Client.GetAsync("v3/packages/acme.demo/1.1.0-RC.1/package.vlpkg"));
        var counter = registry.Services.GetRequiredService<DownloadCounter>();
        await counter.FlushAsync();

        // Without the confirmation it only shows what it would do.
        var plan = await registry.CommandAsync("remove-version", "Acme.Demo", "1.1.0-rc.1", "--reason", "steals tokens");
        Assert.Contains("nothing is changed yet", plan, StringComparison.Ordinal);
        Assert.Contains("acme.demo 1.1.0-RC.1", plan, StringComparison.Ordinal);
        Assert.Equal(2, (await registry.VerifiedTargetsAsync()).Count);

        // A download that was not counted yet must not keep the counter from writing the others.
        await Browser.SucceedAsync(registry.Client.GetAsync("v3/packages/acme.demo/1.1.0-RC.1/package.vlpkg"));
        await Browser.SucceedAsync(registry.Client.GetAsync("v3/packages/acme.demo/1.0.0/package.vlpkg"));
        await registry.CommandAsync("remove-version", "acme.demo", "1.1.0-rc.1", "--reason", "steals tokens", "--yes");
        await counter.FlushAsync();
        Assert.Equal([TestArchive.Target("acme.demo", "1.0.0")], (await registry.VerifiedTargetsAsync()).Keys);
        Assert.False(Directory.Exists(Path.Combine(registry.DataPath, "packages", "acme.demo", "1.1.0-RC.1")));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.NotFound, "not_found", await registry.Client.GetAsync("v3/packages/acme.demo/1.1.0-RC.1/package.vlpkg"));
        Assert.Equal(1, (await registry.GetJsonAsync("api/v1/packages/acme.demo")).GetProperty("versions")[0].GetProperty("downloads").GetInt64());

        // Neither the same number with other bytes nor the same archive returns, in any spelling. The next number is free.
        foreach (var archive in new[] { malicious, TestArchive.Create("acme.demo", "1.1.0-RC.1"), TestArchive.Create("acme.demo", "1.1.0-rc.1") })
        {
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "version_removed", await registry.PushAsync(archive, key));
        }

        await registry.PublishAsync(key, "acme.demo", "1.1.0-rc.2");
        var audit = await registry.CommandAsync("audit");
        Assert.Contains("steals tokens", audit, StringComparison.Ordinal);
        Assert.Contains(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(malicious)), audit, StringComparison.Ordinal);

        // The operator can undo it with the same archive, and only with that one.
        var directory = Directory.CreateDirectory(Path.Combine(registry.Root, "archives")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(directory, "a.vpkg"), TestArchive.Create("acme.demo", "1.1.0-rc.1"));
        var output = new StringWriter();
        await RegistryCommands.ImportAsync(registry.Services, directory, "ana", output);
        Assert.Contains("0 of 1", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("was removed by the operator", output.ToString(), StringComparison.Ordinal);
        await File.WriteAllBytesAsync(Path.Combine(directory, "a.vpkg"), malicious);
        await RegistryCommands.ImportAsync(registry.Services, directory, "ana", output);
        Assert.Contains("1 of 1", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(3, (await registry.VerifiedTargetsAsync()).Count);
    }

    [Fact]
    public async Task ARemovedPackageBlocksItsName()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        var (key, other) = (await ana.CreateKeyAsync(), await bea.CreateKeyAsync());
        await registry.PublishAsync(key, "acme.demo", manifest: "tags = \"json\"");
        await registry.PublishAsync(key, "acme.demo", "1.1.0");
        await registry.PublishAsync(key, "acme.other");
        await Browser.SucceedAsync(ana.PostAsync("api/v1/packages/acme.demo/owners", new { handle = "bea" }));
        await registry.CommandAsync("remove-package", "acme.demo", "--yes");
        Assert.Equal([TestArchive.Target("acme.other", "1.0.0")], (await registry.VerifiedTargetsAsync()).Keys);
        foreach (var route in new[] { "api/v1/packages/acme.demo", "v3/packages/acme.demo/index.json", "api/v1/packages/acme.demo/owners" })
        {
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.NotFound, "not_found", await registry.Client.GetAsync(route));
        }

        Assert.Equal(0, (await registry.GetJsonAsync("api/v1/packages?q=demo")).GetProperty("total").GetInt64());
        Assert.Empty((await bea.GetJsonAsync("api/v1/account/invitations")).EnumerateArray());
        Assert.Equal(1, (await ana.GetJsonAsync("api/v1/account/packages")).GetProperty("total").GetInt64());
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "package_removed", await registry.PushAsync(TestArchive.Create("acme.demo", "2.0.0"), key));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "package_removed", await registry.PushAsync(TestArchive.Create("acme.demo", "2.0.0"), other));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "version_removed", await registry.PushAsync(TestArchive.Create("acme.demo"), other));
        await Assert.ThrowsAsync<RegistryProblem>(() => registry.CommandAsync("remove-package", "acme.demo", "--yes"));
    }

    [Fact]
    public async Task ADisabledAccountLosesItsAccessAndItsVersions()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var mal = await registry.SignUpAsync("mal");
        using var bea = await registry.SignUpAsync("bea");
        var (key, other) = (await mal.CreateKeyAsync(), await bea.CreateKeyAsync());
        await registry.PublishAsync(key, "mal.own");
        await registry.PublishAsync(other, "bea.shared");
        await Browser.SucceedAsync(bea.PostAsync("api/v1/packages/bea.shared/owners", new { handle = "mal" }));
        await Browser.SucceedAsync(mal.PostAsync("api/v1/account/invitations/bea.shared/accept"));
        await registry.PublishAsync(key, "bea.shared", "1.1.0");
        foreach (var (reporter, package) in new[] { (mal, "bea.shared"), (bea, "bea.shared"), (bea, "mal.own") })
        {
            await Browser.SucceedAsync(reporter.PostAsync($"api/v1/packages/{package}/report", new { reason = "other", message = "Look at this." }));
        }

        var plan = await registry.CommandAsync("disable-account", "mal");
        Assert.Contains("mal.own 1.0.0", plan, StringComparison.Ordinal);
        Assert.Contains("bea.shared 1.1.0", plan, StringComparison.Ordinal);
        Assert.Contains("blocks the name 'mal.own'", plan, StringComparison.Ordinal);
        Assert.Contains("1 sessions and 1 API keys", plan, StringComparison.Ordinal);
        await Browser.SucceedAsync(mal.GetAsync("api/v1/auth/me"));

        await registry.CommandAsync("disable-account", "mal", "--reason", "malware", "--yes");

        // What the account reported goes with it, and so do the reports about a name that is now blocked.
        Assert.Equal(
            ["bea bea.shared"],
            registry.Services.GetRequiredService<RegistryDatabase>().Read(static session => session.All(
                "SELECT u.handle, p.name FROM reports r JOIN users u ON u.id = r.user_id JOIN packages p ON p.id = r.package_id",
                static reader => $"{reader.GetString(0)} {reader.GetString(1)}")));
        Assert.Equal([TestArchive.Target("bea.shared", "1.0.0")], (await registry.VerifiedTargetsAsync()).Keys);
        Assert.Equal(["bea"], (await registry.GetJsonAsync("api/v1/packages/bea.shared")).GetProperty("owners").EnumerateArray().Select(static owner => owner.GetString()));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await mal.GetAsync("api/v1/auth/me"));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await registry.PushAsync(TestArchive.Create("mal.new"), key));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.NotFound, "not_found", await registry.Client.GetAsync("api/v1/owners/mal"));

        // Only somebody who knows the password learns that the account is disabled.
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "account_disabled",
            await mal.PostAsync("api/v1/auth/login", new { login = "mal", password = RegistryFixture.Password }));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "invalid_credentials",
            await mal.PostAsync("api/v1/auth/login", new { login = "mal", password = "wrong-password" }));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "package_removed", await registry.PushAsync(TestArchive.Create("mal.own", "2.0.0"), other));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "version_removed", await registry.PushAsync(TestArchive.Create("bea.shared", "1.1.0"), other));
        await registry.PublishAsync(other, "bea.shared", "1.2.0");
        await registry.CommandAsync("disable-account", "mal", "--yes");
    }

    [Fact]
    public async Task ARunningUploadEndsWithTheKeyThatStartedIt()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var hash = Secrets.Hash(await ana.CreateKeyAsync());
        var publisher = registry.Services.GetRequiredService<PackagePublisher>();
        using var staged = await publisher.StageAsync(new MemoryStream(TestArchive.Create()), legacyArchive: false, CancellationToken.None);
        await registry.Services.GetRequiredService<AccountService>().ResetPasswordAsync("ana", "brand-new-password", disableTwoFactor: false, CancellationToken.None);
        var caller = new Caller(1, "ana", IsAdmin: false, new ApiKeyGrant(ApiKeyGrant.AllScopes, "*")) { KeyHash = hash };
        var refused = await Assert.ThrowsAsync<RegistryProblem>(() => publisher.PublishAsync(caller, staged, CancellationToken.None));
        Assert.Equal("unauthenticated", refused.Code);
    }

    [Theory]
    [InlineData("remove-version", "acme.demo")]
    [InlineData("remove-package", "acme.demo", "--force")]
    [InlineData("disable-account")]
    [InlineData("disable-account", "ana", "--reason")]
    [InlineData("set-limits", "ana", "--versions-per-day", "-1")]
    [InlineData("set-limits", "ana", "--total-bytes")]
    [InlineData("audit", "ana")]
    public async Task CommandsWithOtherArgumentsDoNothing(string command, params string[] args)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        Assert.False(await ModerationCommands.RunAsync(registry.Services, command, args, TextWriter.Null));
    }
}
