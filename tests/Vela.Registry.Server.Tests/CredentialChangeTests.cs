using System.Net;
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
        await Browser.SucceedAsync(ana.PostAsync("api/v1/auth/login", new { login = "ana", password = NewPassword }));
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
            () => packages.SetDeprecationAsync(caller, "acme.demo", "1.0.0", new DeprecationRequest("legacy", null, null), CancellationToken.None));

        Assert.Equal(2, (await registry.GetJsonAsync("api/v1/packages/acme.demo/owners")).GetArrayLength());
        Assert.Equal(1, (await registry.GetJsonAsync("api/v1/packages/bea.demo/owners")).GetArrayLength());
        Assert.Empty((await cleo.GetJsonAsync("api/v1/account/invitations")).EnumerateArray());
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
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASignInWithThePreviousPasswordDoesNotOutliveTheChange(bool reset)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var accounts = registry.Services.GetRequiredService<AccountService>();
        var guard = registry.Services.GetRequiredService<RequestGuard>();
        var proven = await accounts.SignInAsync(new LoginRequest("ana", RegistryFixture.Password, null), network: 1, CancellationToken.None);
        if (reset)
        {
            await accounts.ResetPasswordAsync("ana", NewPassword, disableTwoFactor: false, CancellationToken.None);
        }
        else
        {
            await Browser.SucceedAsync(ana.PutAsync("api/v1/account/password", new { currentPassword = RegistryFixture.Password, newPassword = NewPassword }));
        }

        var problem = await Assert.ThrowsAsync<RegistryProblem>(() => guard.SignInAsync(new DefaultHttpContext(), proven));
        Assert.Equal("invalid_credentials", problem.Code);
        Assert.Equal((reset ? 0 : 1, 0), CountCredentials(registry));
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
}
