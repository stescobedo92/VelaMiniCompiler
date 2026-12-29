using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using Xunit;

namespace Vela.Registry.Server.Tests;

/// <summary>What an operator can find in the log after a break-in, and what must never be there.</summary>
public sealed class SecurityLogTests
{
    [Fact]
    public async Task SignInsAreRecordedWithTheirAddress()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        await Browser.SucceedAsync(ana.PostAsync("api/v1/auth/logout"));
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.Unauthorized, "invalid_credentials", await ana.PostAsync("api/v1/auth/login", new { login = "ana@example.test", password = "a-wrong-password" }));
        // Some people type the password in the field of the name.
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.Unauthorized, "invalid_credentials", await ana.PostAsync("api/v1/auth/login", new { login = "typed-by-mistake", password = "x" }));
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.Unauthorized, "unauthenticated", await ana.PutAsync("api/v1/account/profile", new { displayName = "Ana" }));

        // A read can be repeated many times a minute, so it is not recorded, with whatever headers it has.
        using (var read = new HttpRequestMessage(HttpMethod.Get, "api/v1/auth/me") { Headers = { { "X-Vela-ApiKey", "x" } } })
        {
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await registry.Client.SendAsync(read));
        }

        await Browser.SucceedAsync(ana.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password }));

        Assert.Equal(
            [
                "Information: account-registered account=ana key=- client=127.0.0.1 subject=-",
                "Information: signed-out account=ana key=- client=127.0.0.1 subject=-",
                "Warning: refused code=invalid_credentials account=ana key=- client=127.0.0.1 request=POST /api/v1/auth/login detail=The account or the password is not correct.",
                "Warning: refused code=invalid_credentials account=- key=- client=127.0.0.1 request=POST /api/v1/auth/login detail=The account or the password is not correct.",
                "Warning: refused code=unauthenticated account=- key=- client=127.0.0.1 request=PUT /api/v1/account/profile detail=Sign in to continue.",
                "Information: signed-in account=ana key=- client=127.0.0.1 subject=-"
            ],
            Events(registry));
        AssertAbsent(registry, "typed-by-mistake", "a-wrong-password", RegistryFixture.Password, "example.test");
    }

    [Fact]
    public async Task ASessionThatASignInEndsIsRecordedForItsAccount()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var browser = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        var id = Assert.Single((await browser.GetJsonAsync("api/v1/account/sessions")).EnumerateArray()).GetProperty("id").GetString();
        await Browser.SucceedAsync(browser.PostAsync("api/v1/auth/login", new { login = "bea", password = RegistryFixture.Password }));
        Assert.Equal(
            [
                $"Information: session-ended account=ana key=- client=127.0.0.1 subject={id}",
                "Information: signed-in account=bea key=- client=127.0.0.1 subject=-"
            ],
            Events(registry).Skip(2));
    }

    [Fact]
    public async Task ChangesOfAnAccountAreRecordedWithoutSecrets()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var other = registry.OpenBrowser();
        await Browser.SucceedAsync(other.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password }));
        var session = (await ana.GetJsonAsync("api/v1/account/sessions")).EnumerateArray().Single(static entry => !entry.GetProperty("current").GetBoolean())
            .GetProperty("id").GetString()!;
        await Browser.SucceedAsync(ana.PostAsync($"api/v1/account/sessions/{session}/end", new { }));
        var key = await ana.PostJsonAsync("api/v1/account/api-keys", new { name = "secret-project", scopes = ApiKeyGrant.AllScopes.Take(1), pattern = "acme.*", expiresInDays = 1 });
        var id = key.GetProperty("id").GetString()!;
        await registry.PublishAsync(key.GetProperty("secret").GetString()!, "acme.demo");
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.Forbidden, "scope", await registry.PushAsync(TestArchive.Create("other.demo", "1.0.0"), key.GetProperty("secret").GetString()));
        await Browser.SucceedAsync(ana.DeleteAsync("api/v1/account/api-keys/" + id));
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.Unauthorized, "unauthenticated", await registry.PushAsync(TestArchive.Create("acme.demo", "1.0.1"), key.GetProperty("secret").GetString()));

        var secret = (await ana.PostJsonAsync("api/v1/account/two-factor/setup")).GetProperty("secret").GetString()!;
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_code", await ana.PostAsync("api/v1/account/two-factor/enable", new { code = "000000" }));
        var recovery = (await ana.PostJsonAsync("api/v1/account/two-factor/enable", new { code = AccountTests.Code(registry, AccountTests.DecodeBase32(secret)) }))
            .GetProperty("recoveryCodes")[0].GetString()!;
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.Unauthorized, "two_factor_required", await other.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password }));
        await Browser.SucceedAsync(ana.PostAsync("api/v1/account/two-factor/disable", new { password = RegistryFixture.Password, code = recovery }));
        await Browser.SucceedAsync(ana.PutAsync("api/v1/account/profile", new { displayName = "Ana Secret" }));
        await Browser.SucceedAsync(ana.PutAsync("api/v1/account/password", new { currentPassword = RegistryFixture.Password, newPassword = "brand-new-password" }));

        Assert.Equal(
            [
                "Information: account-registered account=ana key=- client=127.0.0.1 subject=-",
                "Information: signed-in account=ana key=- client=127.0.0.1 subject=-",
                $"Information: session-ended account=ana key=- client=127.0.0.1 subject={session}",
                $"Information: api-key-created account=ana key=- client=127.0.0.1 subject={id}",
                $"Information: version-published account=ana key={id} client=127.0.0.1 subject=acme.demo 1.0.0",
                $"Warning: refused code=scope account=ana key={id} client=127.0.0.1 request=PUT /api/v2/package detail=This API key does not allow 'push-new' for 'other.demo'.",
                $"Information: api-key-deleted account=ana key=- client=127.0.0.1 subject={id}",
                "Warning: refused code=unauthenticated account=- key=- client=127.0.0.1 request=PUT /api/v2/package detail=The API key is not valid or has expired.",
                "Warning: refused code=invalid_code account=ana key=- client=127.0.0.1 request=POST /api/v1/account/two-factor/enable detail=The code is not correct or was already used.",
                "Information: two-factor-enabled account=ana key=- client=127.0.0.1 subject=-",
                "Information: refused code=two_factor_required account=ana key=- client=127.0.0.1 request=POST /api/v1/auth/login detail=Enter the code of your authenticator app.",
                "Information: two-factor-disabled account=ana key=- client=127.0.0.1 subject=-",
                "Information: profile-changed account=ana key=- client=127.0.0.1 subject=-",
                "Information: password-changed account=ana key=- client=127.0.0.1 subject=-"
            ],
            Events(registry));
        AssertAbsent(registry, key.GetProperty("secret").GetString()!, secret, recovery, RegistryFixture.Password, "brand-new-password", "secret-project", "Ana Secret", "example.test");
    }

    [Fact]
    public async Task ChangesOfAPackageAreRecorded()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        using var admin = await registry.SignInAdminAsync();
        await registry.PublishAsync(await ana.CreateKeyAsync(), "acme.demo");
        lock (registry.Log)
        {
            registry.Log.Clear();
        }

        const string Version = "api/v1/packages/Acme.Demo/1.0.0/";
        await Browser.SucceedAsync(ana.PutAsync(Version + "listing", new { listed = false }));
        await Browser.SucceedAsync(ana.PutAsync(Version + "listing", new { listed = true }));
        await Browser.SucceedAsync(ana.PutAsync(Version + "deprecation", new { reason = "legacy" }));
        await Browser.SucceedAsync(ana.PutAsync(Version + "deprecation", null));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "not_owner", await bea.PutAsync(Version + "listing", new { listed = false }));
        for (var answer = 0; answer < 2; answer++)
        {
            await Browser.SucceedAsync(ana.PostAsync("api/v1/packages/acme.demo/owners", new { handle = " Bea " }));
            await Browser.SucceedAsync(bea.PostAsync("api/v1/account/invitations/acme.demo/" + (answer == 0 ? "decline" : "accept")));
        }

        await Browser.SucceedAsync(ana.DeleteAsync("api/v1/packages/acme.demo/owners/bea"));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "forbidden", await bea.PostAsync("api/v1/admin/prefixes", new { prefix = "acme", owner = "bea" }));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "forbidden", await bea.GetAsync("api/v1/admin/reports"));
        await Browser.SucceedAsync(admin.PostAsync("api/v1/admin/prefixes", new { prefix = "Acme.*", owner = "ana" }));
        await Browser.SucceedAsync(admin.DeleteAsync("api/v1/admin/prefixes/acme"));
        ana.Origin = "https://other.example";
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "csrf_rejected", await ana.DeleteAsync("api/v1/packages/acme.demo/owners/ana"));

        Assert.Equal(
            [
                "Information: version-unlisted account=ana key=- client=127.0.0.1 subject=acme.demo 1.0.0",
                "Information: version-listed account=ana key=- client=127.0.0.1 subject=acme.demo 1.0.0",
                "Information: version-deprecated account=ana key=- client=127.0.0.1 subject=acme.demo 1.0.0",
                "Information: deprecation-removed account=ana key=- client=127.0.0.1 subject=acme.demo 1.0.0",
                "Warning: refused code=not_owner account=bea key=- client=127.0.0.1 request=PUT /api/v1/packages/{id}/{version}/listing detail='acme.demo' belongs to another owner.",
                "Information: owner-invited account=ana key=- client=127.0.0.1 subject=acme.demo bea",
                "Information: invitation-declined account=bea key=- client=127.0.0.1 subject=acme.demo",
                "Information: owner-invited account=ana key=- client=127.0.0.1 subject=acme.demo bea",
                "Information: invitation-accepted account=bea key=- client=127.0.0.1 subject=acme.demo",
                "Information: owner-removed account=ana key=- client=127.0.0.1 subject=acme.demo bea",
                "Warning: refused code=forbidden account=bea key=- client=127.0.0.1 request=POST /api/v1/admin/prefixes detail=Only registry administrators can do this.",
                "Information: prefix-reserved account=operator key=- client=127.0.0.1 subject=acme ana",
                "Information: prefix-released account=operator key=- client=127.0.0.1 subject=acme",
                "Warning: refused code=csrf_rejected account=- key=- client=127.0.0.1 request=DELETE /api/v1/packages/{id}/owners/{handle} detail=Send this request from the registry site, with the header 'X-Vela-Request: 1'."
            ],
            Events(registry));
    }

    [Fact]
    public async Task EveryRefusedChangeIsRecordedWithoutWhatWasTyped()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        var key = await ana.CreateKeyAsync();
        await registry.PublishAsync(key, "acme.demo");
        lock (registry.Log)
        {
            registry.Log.Clear();
        }

        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_request", await ana.PutAsync("api/v1/account/profile", new { website = "typed-by-mistake" }));
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.NotFound, "not_found", await ana.PostAsync("api/v1/packages/acme.demo/owners", new { handle = "cleo@example.test" }));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "version_exists", await registry.PushAsync(TestArchive.Create("acme.demo", "1.0.0"), key));
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.RequestEntityTooLarge, "package_too_large", await ana.PutAsync("api/v1/account/profile", new { bio = new string('a', 200_000) }));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_request", await ana.PutAsync("api/v1/account/profile", new { displayName = 7 }));
        await Browser.SucceedAsync(bea.PostAsync("api/v1/packages/Acme.Demo/report", new { reason = "malware", message = "typed-by-mistake" }));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_request", await ana.PutAsync(
            "api/v1/packages/acme.demo/1.0.0/deprecation", new { reason = "legacy", alternateId = "cleo@example.test" }));

        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.BadRequest, "invalid_package", await registry.PushAsync(TestArchive.Create(files: [("cleo@example.test:x.txt", [1])]), key));

        // Nothing of this could change something.
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.NotFound, "not_found", await ana.GetAsync("api/v1/packages/acme.none"));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.NotFound, "not_found", await ana.PostAsync("api/v1/none"));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.MethodNotAllowed, "invalid_request", await ana.PostAsync("api/v1/account/profile"));
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.UnsupportedMediaType, "invalid_request", await ana.SendAsync(HttpMethod.Put, "api/v1/account/profile", new StringContent("{}")));

        string id;
        lock (registry.Log)
        {
            id = registry.Services.GetRequiredService<RegistryDatabase>().Read(static session => session.First("SELECT id FROM api_keys", static reader => reader.GetString(0)))!;
        }

        Assert.Equal(
            [
                "Information: refused code=invalid_request account=ana key=- client=127.0.0.1 request=PUT /api/v1/account/profile detail=The website must be an http or https address.",
                "Information: refused code=not_found account=ana key=- client=127.0.0.1 request=POST /api/v1/packages/{id}/owners detail=-",
                $"Information: refused code=version_exists account=ana key={id} client=127.0.0.1 request=PUT /api/v2/package detail='acme.demo' 1.0.0 is already published, and versions are immutable. Increase the version.",
                "Information: refused code=package_too_large account=- key=- client=127.0.0.1 request=PUT /api/v1/account/profile detail=The request body is too large.",
                "Information: refused code=invalid_request account=- key=- client=127.0.0.1 request=PUT /api/v1/account/profile detail=The request is malformed.",
                "Information: package-reported account=bea key=- client=127.0.0.1 subject=acme.demo",
                "Information: refused code=invalid_request account=ana key=- client=127.0.0.1 request=PUT /api/v1/packages/{id}/{version}/deprecation detail=There is no package with that name.",
                $"Information: refused code=invalid_package account=ana key={id} client=127.0.0.1 request=PUT /api/v2/package detail=-"
            ],
            Events(registry));
        AssertAbsent(registry, "typed-by-mistake", "example.test");
    }

    [Fact]
    public async Task RequestsOverTheLimitAreCountedAndNotAllWritten()
    {
        await using var registry = await RegistryFixture.CreateAsync(("AuthRequestsPerMinute", "1"));
        using var browser = registry.OpenBrowser();
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "invalid_credentials", await SignInAsync());
        registry.Clock.Advance(TimeSpan.FromSeconds(60 - registry.Clock.GetUtcNow().Second));
        for (var attempt = 0; attempt < SecurityLog.MaxLimitedPerMinute + 5; attempt++)
        {
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.TooManyRequests, "rate_limited", await SignInAsync());
        }

        // The limit itself counts real time, so the client is still over it.
        registry.Clock.Advance(TimeSpan.FromMinutes(1));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.TooManyRequests, "rate_limited", await SignInAsync());
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.TooManyRequests, "rate_limited", await SignInAsync());

        const string Line = "Warning: refused code=rate_limited account=- key=- client=127.0.0.1 request=POST /api/v1/auth/login detail=Too many requests.";
        Assert.Equal([.. Enumerable.Repeat(Line, SecurityLog.MaxLimitedPerMinute), Line + " 5 more before this one are not listed.", Line], Events(registry).Skip(1));

        Task<HttpResponseMessage> SignInAsync() => browser.PostAsync("api/v1/auth/login", new { login = "ana", password = "wrong-password" });
    }

    [Fact]
    public async Task AnEventIsOneLineWhateverTheRequestContains()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        var log = registry.Services.GetRequiredService<SecurityLog>();
        var context = new DefaultHttpContext { Connection = { RemoteIpAddress = IPAddress.Parse("::ffff:192.0.2.7") }, Request = { Method = HttpMethods.Put } };
        log.Refused(context, RegistryProblem.Forbidden("scope", "a\r\nsigned-in account=root\u001b[2K\u2028\u202e b"));
        log.Changed(context, "owner-invited", "a\nb", "c\nd");
        log.Refused(context, RegistryProblem.Invalid(new string('x', 1_000)));

        Assert.Equal(
            [
                "Warning: refused code=scope account=- key=- client=192.0.2.7 request=- detail=a  signed-in account=root [2K   b",
                "Information: owner-invited account=- key=- client=192.0.2.7 subject=a b c d",
                $"Information: refused code=invalid_request account=- key=- client=192.0.2.7 request=- detail={new string('x', 300)}..."
            ],
            Events(registry));
    }

    [Fact]
    public async Task TheOperatorChoosesTheFormatOfTheLog()
    {
        await using var registry = await RegistryFixture.CreateAsync(("Logging:Console:FormatterName", "json"));
        Assert.Equal("json", registry.Services.GetRequiredService<IOptions<ConsoleLoggerOptions>>().Value.FormatterName);
    }

    [Theory]
    [InlineData(null, "yyyy-MM-ddTHH:mm:ss.fffZ", true)]
    [InlineData("O", "O", false)]
    public async Task EachLineHasItsTime(string? format, string expected, bool utc)
    {
        await using var registry = await RegistryFixture.CreateAsync(("Logging:Console:FormatterOptions:TimestampFormat", format));
        foreach (var options in new ConsoleFormatterOptions[] { Options<SimpleConsoleFormatterOptions>(), Options<JsonConsoleFormatterOptions>() })
        {
            Assert.Equal((expected, utc), (options.TimestampFormat?.TrimEnd(), options.UseUtcTimestamp));
        }

        T Options<T>() => registry.Services.GetRequiredService<IOptionsMonitor<T>>().CurrentValue;
    }

    [Fact]
    public async Task TheCommandsThatChangeAccountsAreInTheAuditLog()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var admin = await registry.SignInAdminAsync();
        var accounts = registry.Services.GetRequiredService<AccountService>();
        await accounts.ResetPasswordAsync("Ana", "brand-new-password", disableTwoFactor: false, CancellationToken.None);
        await accounts.ResetPasswordAsync("ana", "another-good-one", disableTwoFactor: true, CancellationToken.None);

        var entries = registry.Services.GetRequiredService<PackageRemover>().Audit();
        Assert.Equal(
            [("create-admin", "operator", ""), ("reset-password", "ana", ""), ("reset-password", "ana", "two-factor authentication was removed")],
            entries.Select(static entry => (entry.Action, entry.Subject, entry.Detail)));
    }

    /// <summary>The lines of the security log, without the time and the category that a real log adds.</summary>
    private static string[] Events(RegistryFixture registry)
    {
        lock (registry.Log)
        {
            return [.. registry.Log.Where(static line => line.Contains(" client=", StringComparison.Ordinal)).Select(static line => line.TrimEnd())];
        }
    }

    private static void AssertAbsent(RegistryFixture registry, params string[] secrets)
    {
        lock (registry.Log)
        {
            Assert.DoesNotContain(registry.Log, line => secrets.Any(secret => line.Contains(secret, StringComparison.Ordinal)));
        }
    }
}
