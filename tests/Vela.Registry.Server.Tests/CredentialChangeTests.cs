using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Vela.Registry.Server.Tests;

/// <summary>A change of credentials must also stop what was in progress when it was made.</summary>
public sealed class CredentialChangeTests
{
    private const string NewPassword = "brand-new-password";

    [Fact]
    public async Task AResetRefusesTheAccountChangesInProgress()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var accounts = registry.Services.GetRequiredService<AccountService>();
        var code = await StartTwoFactorAsync(registry, ana);
        var caller = await registry.AuthenticateAsync(ana);
        await AssertRefusedAsync(
            registry,
            () => accounts.ResetPasswordAsync("ana", NewPassword, disableTwoFactor: false, CancellationToken.None),
            () => accounts.UpdateProfileAsync(caller, new ProfileRequest("Eve", "bio", "https://other.example"), CancellationToken.None),
            () => accounts.DeleteApiKeyAsync(caller, "0011223344556677", CancellationToken.None),
            () => accounts.EndSessionAsync(caller, "0011223344556677", new ConfirmationRequest(null), CancellationToken.None),
            () => accounts.CreateApiKeyAsync(caller, new ApiKeyRequest("ci", ApiKeyGrant.AllScopes, "*", 30, null), CancellationToken.None),
            () => accounts.ChangePasswordAsync(caller, new PasswordRequest(RegistryFixture.Password, "another-good-one", false), CancellationToken.None),
            () => accounts.EnableTwoFactorAsync(caller, new EnableTwoFactorRequest(code, null), CancellationToken.None),
            () => accounts.SetupTwoFactorAsync(caller, CancellationToken.None));

        Assert.Equal((0, 0), CountCredentials(registry));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await ana.GetAsync("api/v1/auth/me"));
        foreach (var password in new[] { RegistryFixture.Password, "another-good-one" })
        {
            await RegistryFixture.AssertProblemAsync(
                HttpStatusCode.Unauthorized, "invalid_credentials", await ana.PostAsync("api/v1/auth/login", new { login = "ana", password }));
        }

        // Without a code: two-factor authentication did not start.
        Assert.Equal(JsonValueKind.Null, (await ana.PostJsonAsync("api/v1/auth/login", new { login = "ana", password = NewPassword })).GetProperty("website").ValueKind);
    }

    [Fact]
    public async Task AResetRefusesToRemoveTheSecondFactor()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var accounts = registry.Services.GetRequiredService<AccountService>();
        var recovery = (await ana.PostJsonAsync("api/v1/account/two-factor/enable", new { code = await StartTwoFactorAsync(registry, ana) }))
            .GetProperty("recoveryCodes")[0].GetString();
        var caller = await registry.AuthenticateAsync(ana);
        await AssertRefusedAsync(
            registry,
            () => accounts.ResetPasswordAsync("ana", NewPassword, disableTwoFactor: false, CancellationToken.None),
            () => accounts.DisableTwoFactorAsync(caller, new DisableTwoFactorRequest(RegistryFixture.Password, recovery), CancellationToken.None));
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.Unauthorized, "two_factor_required", await ana.PostAsync("api/v1/auth/login", new { login = "ana", password = NewPassword }));
    }

    [Fact]
    public async Task AResetRefusesThePackageChangesInProgress()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        using var cleo = await registry.SignUpAsync("cleo");
        await registry.PublishAsync(await ana.CreateKeyAsync(), "acme.demo");
        await registry.PublishAsync(await bea.CreateKeyAsync(), "bea.demo");
        await Browser.SucceedAsync(ana.PostAsync("api/v1/packages/acme.demo/owners", new { handle = "bea" }));
        await Browser.SucceedAsync(bea.PostAsync("api/v1/account/invitations/acme.demo/accept"));
        await Browser.SucceedAsync(bea.PostAsync("api/v1/packages/bea.demo/owners", new { handle = "ana" }));
        var accounts = registry.Services.GetRequiredService<AccountService>();
        var packages = registry.Services.GetRequiredService<PackageManager>();
        var caller = await registry.AuthenticateAsync(ana);
        await AssertRefusedAsync(
            registry,
            () => accounts.ResetPasswordAsync("ana", NewPassword, disableTwoFactor: false, CancellationToken.None),
            () => packages.InviteAsync(caller, "acme.demo", new HandleRequest("cleo"), CancellationToken.None),
            () => packages.RemoveOwnerAsync(caller, "acme.demo", "bea", CancellationToken.None),
            () => packages.AnswerInvitationAsync(caller, "bea.demo", accept: true, CancellationToken.None),
            () => packages.SetListedAsync(caller, "acme.demo", "1.0.0", new ListingRequest(false), CancellationToken.None),
            () => packages.ReportAsync(caller, "bea.demo", new ReportRequest("malware", "text"), CancellationToken.None),
            () => packages.SetDeprecationAsync(caller, "acme.demo", "1.0.0", new DeprecationRequest("legacy", null, null), CancellationToken.None));

        Assert.Equal(2, (await registry.GetJsonAsync("api/v1/packages/acme.demo/owners")).GetArrayLength());
        Assert.Equal(1, (await registry.GetJsonAsync("api/v1/packages/bea.demo/owners")).GetArrayLength());
        Assert.Empty((await cleo.GetJsonAsync("api/v1/account/invitations")).EnumerateArray());
        Assert.Empty(packages.Reports(skip: 0, take: 10).Items);
        Assert.True((await registry.VerifiedTargetsAsync()).ContainsKey(TestArchive.Target("acme.demo", "1.0.0")));
    }

    [Fact]
    public async Task AResetRefusesThePrefixChangesInProgress()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var admin = await registry.SignInAdminAsync();
        await Browser.SucceedAsync(admin.PostAsync("api/v1/admin/prefixes", new { prefix = "acme", owner = "operator" }));
        var accounts = registry.Services.GetRequiredService<AccountService>();
        var packages = registry.Services.GetRequiredService<PackageManager>();
        var caller = await registry.AuthenticateAsync(admin);
        await AssertRefusedAsync(
            registry,
            () => accounts.ResetPasswordAsync("operator", NewPassword, disableTwoFactor: false, CancellationToken.None),
            () => packages.ReservePrefixAsync(caller, new PrefixEntry("other", "operator"), CancellationToken.None),
            () => packages.ReleasePrefixAsync(caller, "acme", CancellationToken.None));
        Assert.Equal("acme", Assert.Single(packages.Prefixes()).Prefix);
    }

    [Theory]
    [InlineData("reset-password", 0)]
    [InlineData("disable-account", 0)]
    [InlineData("password", 1)]
    public async Task ASignInWithThePreviousPasswordDoesNotOutliveTheChange(string change, int sessions)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var accounts = registry.Services.GetRequiredService<AccountService>();
        var guard = registry.Services.GetRequiredService<RequestGuard>();
        var proven = await accounts.SignInAsync(new LoginRequest("ana", RegistryFixture.Password, null), network: 1, CancellationToken.None);
        if (change == "reset-password")
        {
            await accounts.ResetPasswordAsync("ana", NewPassword, disableTwoFactor: false, CancellationToken.None);
        }
        else if (change == "disable-account")
        {
            await registry.CommandAsync(change, "ana", "--yes");
        }
        else
        {
            await Browser.SucceedAsync(ana.PutAsync("api/v1/account/password", new { currentPassword = RegistryFixture.Password, newPassword = NewPassword }));
        }

        var problem = await Assert.ThrowsAsync<RegistryProblem>(() => guard.SignInAsync(new DefaultHttpContext(), proven));
        Assert.Equal("invalid_credentials", problem.Code);
        Assert.Equal((sessions, 0), CountCredentials(registry));
    }

    [Fact]
    public async Task OnlyTheSecretThatTheCodeProvedIsEnabled()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var accounts = registry.Services.GetRequiredService<AccountService>();
        var code = await StartTwoFactorAsync(registry, ana);
        var caller = await registry.AuthenticateAsync(ana);
        var (_, enable) = await InterleaveAsync(
            registry,
            () => accounts.SetupTwoFactorAsync(caller, CancellationToken.None),
            () => accounts.EnableTwoFactorAsync(caller, new EnableTwoFactorRequest(code, null), CancellationToken.None));
        Assert.Equal("conflict", (await Assert.ThrowsAsync<RegistryProblem>(() => enable[0])).Code);
        Assert.False((await ana.GetJsonAsync("api/v1/auth/me")).GetProperty("twoFactorEnabled").GetBoolean());
    }

    [Fact]
    public async Task ChangingThePasswordReplacesTheTokenOfTheSession()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var copy = registry.OpenBrowser();
        copy.Cookies.Add(registry.Address, new Cookie("vela-session", ana.Cookies.GetCookies(registry.Address)["vela-session"]!.Value));
        await copy.GetJsonAsync("api/v1/auth/me");
        await Browser.SucceedAsync(ana.PutAsync("api/v1/account/password", new { currentPassword = RegistryFixture.Password, newPassword = NewPassword }));
        await ana.GetJsonAsync("api/v1/auth/me");
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await copy.GetAsync("api/v1/auth/me"));
    }

    [Fact]
    public async Task ASessionThatEndsWhileItIsRenewedIsRefused()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        registry.Clock.Advance(TimeSpan.FromDays(2));
        await AssertRefusedAsync(
            registry,
            () => registry.Services.GetRequiredService<AccountService>().ResetPasswordAsync("ana", NewPassword, disableTwoFactor: false, CancellationToken.None),
            () => registry.AuthenticateAsync(ana));
    }

    [Fact]
    public async Task AnAnswerHasOneSessionCookie()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        registry.Clock.Advance(TimeSpan.FromDays(2));
        using var response = await ana.PutAsync("api/v1/account/password", new { currentPassword = RegistryFixture.Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Single(response.Headers.GetValues("Set-Cookie"));
        await ana.GetJsonAsync("api/v1/auth/me");
    }

    [Theory]
    [InlineData("acme.demo", HttpStatusCode.Unauthorized, "unauthenticated")]
    [InlineData("Acme.Demo", HttpStatusCode.BadRequest, "invalid_package")]
    public async Task ARefusedRequestDoesNotBringBackTheReplacedCookie(string package, HttpStatusCode status, string code)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        registry.Clock.Advance(TimeSpan.FromDays(2));

        // The upload renews its session when it begins, and the password changes before it ends.
        var rest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var body = new MultipartFormDataContent { { new HeldContent(TestArchive.Create(package, "1.0.0"), rest.Task), "package", "package.vpkg" } };
        var upload = ana.SendAsync(HttpMethod.Put, "api/v2/package", body);
        await PublicationTests.WaitUntilAsync(() => Directory.GetDirectories(registry.UploadsPath).Length == 1);
        await Browser.SucceedAsync(ana.PutAsync("api/v1/account/password", new { currentPassword = RegistryFixture.Password, newPassword = NewPassword }));
        rest.SetResult();

        using var refused = await upload;
        Assert.False(refused.Headers.Contains("Set-Cookie"));
        await RegistryFixture.AssertProblemAsync(status, code, refused);
        await ana.GetJsonAsync("api/v1/auth/me");
    }

    [Fact]
    public async Task ARequestThatTheServerCannotReadDoesNotSendACookie()
    {
        await using var registry = await RegistryFixture.CreateAsync(("MaxPackageBytes", "1024"));
        using var ana = await registry.SignUpAsync("ana");
        registry.Clock.Advance(TimeSpan.FromDays(2));

        // JSON content has no known length, so the limit is reached after the session was renewed.
        using var body = new MultipartFormDataContent { { JsonContent.Create(new string('a', 300_000)), "other" } };
        using var refused = await ana.SendAsync(HttpMethod.Put, "api/v2/package", body);
        Assert.False(refused.Headers.Contains("Set-Cookie"));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.RequestEntityTooLarge, "package_too_large", refused);
    }

    private static async Task AssertRefusedAsync(RegistryFixture registry, Func<Task> change, params Func<Task>[] requests)
    {
        var (changed, started) = await InterleaveAsync(registry, change, requests);
        await changed;
        foreach (var request in started)
        {
            Assert.Equal("unauthenticated", (await Assert.ThrowsAsync<RegistryProblem>(() => request)).Code);
        }
    }

    /// <summary>
    /// Starts the change and then the requests while another write holds the database. Each one has read what it needs when it
    /// begins to wait, and they write in the order in which they started.
    /// </summary>
    private static async Task<(Task Change, Task[] Requests)> InterleaveAsync(RegistryFixture registry, Func<Task> change, params Func<Task>[] requests) =>
        await registry.Services.GetRequiredService<RegistryDatabase>().WriteAsync(_ => (change(), Array.ConvertAll(requests, static request => request())));

    private static async Task<string> StartTwoFactorAsync(RegistryFixture registry, Browser browser)
    {
        var secret = AccountTests.DecodeBase32((await browser.PostJsonAsync("api/v1/account/two-factor/setup")).GetProperty("secret").GetString()!);
        return AccountTests.Code(registry, secret);
    }

    private static (long Sessions, long Keys) CountCredentials(RegistryFixture registry) => registry.Services.GetRequiredService<RegistryDatabase>().Read(
        static session => (session.Number("SELECT count(*) FROM sessions"), session.Number("SELECT count(*) FROM api_keys")));

    /// <summary>Sends half of the bytes, and the rest when the test says so.</summary>
    private sealed class HeldContent(byte[] content, Task rest) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(content.AsMemory(0, content.Length / 2));
            await stream.FlushAsync();
            await rest;
            await stream.WriteAsync(content.AsMemory(content.Length / 2));
        }

        protected override bool TryComputeLength(out long length)
        {
            length = content.Length;
            return true;
        }
    }
}
