using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Vela.Registry.Server.Tests;

public sealed class AccountTests
{
    // RFC 6238, appendix B, reduced to six digits.
    [Theory]
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1111111111, "050471")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    [InlineData(20000000000, "353130")]
    public void OneTimeCodesMatchTheSpecification(long time, string expected) =>
        Assert.Equal(expected, OneTimeCodes.Compute(Encoding.ASCII.GetBytes("12345678901234567890"), time / 30));

    [Theory]
    [InlineData("", "")]
    [InlineData("f", "MY")]
    [InlineData("foobar", "MZXW6YTBOI")]
    public void Base32MatchesTheSpecification(string text, string expected) => Assert.Equal(expected, OneTimeCodes.EncodeBase32(Encoding.ASCII.GetBytes(text)));

    [Fact]
    public async Task RegistrationSignsInAndSessionsEnd()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var cookie = ana.Cookies.GetCookies(registry.Address)["vela-session"]!;
        Assert.True(cookie.HttpOnly);
        var me = await ana.GetJsonAsync("api/v1/auth/me");
        Assert.Equal("ana", me.GetProperty("handle").GetString());
        Assert.False(me.GetProperty("isAdmin").GetBoolean());

        await Browser.SucceedAsync(ana.PostAsync("api/v1/auth/logout"));
        using var stolen = registry.OpenBrowser();
        stolen.Cookies.Add(registry.Address, new Cookie("vela-session", cookie.Value));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await stolen.GetAsync("api/v1/auth/me"));
    }

    [Fact]
    public async Task ARequestCannotChooseWhatOnlyTheServerDecides()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var browser = registry.OpenBrowser();
        await Browser.SucceedAsync(browser.PostAsync(
            "api/v1/auth/register", new { handle = "ana", email = "ana@example.test", password = RegistryFixture.Password, isAdmin = true, is_admin = 1, id = 7 }));
        await Browser.SucceedAsync(browser.PutAsync("api/v1/account/profile", new { displayName = "Ana", isAdmin = true, handle = "root", twoFactorEnabled = true }));
        var me = await browser.GetJsonAsync("api/v1/auth/me");
        Assert.Equal(("ana", false, false), (me.GetProperty("handle").GetString(), me.GetProperty("isAdmin").GetBoolean(), me.GetProperty("twoFactorEnabled").GetBoolean()));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "forbidden", await browser.GetAsync("api/v1/admin/reports"));
    }

    [Fact]
    public async Task SessionsSlideWhileUsedAndExpireWhenIdle()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var used = await registry.SignUpAsync("ana");
        using var idle = registry.OpenBrowser();
        await Browser.SucceedAsync(idle.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password }));
        for (var use = 0; use < 2; use++)
        {
            registry.Clock.Advance(TimeSpan.FromDays(10));
            await used.GetJsonAsync("api/v1/auth/me");
        }

        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await idle.GetAsync("api/v1/auth/me"));
    }

    [Fact]
    public async Task ASessionEndsThirtyDaysAfterTheSignInHoweverMuchItIsUsed()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        for (var day = 0; day < 29; day++)
        {
            registry.Clock.Advance(TimeSpan.FromDays(1));
            await ana.GetJsonAsync("api/v1/auth/me");
        }

        // A new token for the same session does not extend it.
        await Browser.SucceedAsync(ana.PutAsync("api/v1/account/password", new { currentPassword = RegistryFixture.Password, newPassword = "another-good-one" }));
        registry.Clock.Advance(TimeSpan.FromDays(1));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await ana.GetAsync("api/v1/auth/me"));
    }

    [Fact]
    public async Task ASessionFromBeforeTheMaximumAgeEndsWithTheUpgrade()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        await registry.StopAsync();
        var path = Path.Combine(registry.DataPath, RegistrySettings.DatabaseFile);
        File.Delete(path);
        var token = Secrets.CreateToken();
        using (var old = new RegistrySession(new SqliteConnection($"Data Source={path};Pooling=False")))
        {
            old.Connection.Open();
            RegistrySchema.Migrate(old, 5);
            var now = registry.Clock.GetUtcNow();
            old.Execute("INSERT INTO users(id, handle, email, password_hash, created_at) VALUES(1, 'ana', 'ana@example.test', '', 0)");
            old.Execute(
                "INSERT INTO sessions(hash, user_id, created_at, expires_at) VALUES($hash, 1, $created, $expires)",
                ("$hash", Secrets.Hash(token)), ("$created", now.AddDays(-31)), ("$expires", now.AddDays(13)));
        }

        await registry.StartAsync();
        using var ana = registry.OpenBrowser();
        ana.Cookies.Add(registry.Address, new Cookie("vela-session", token));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await ana.GetAsync("api/v1/auth/me"));
    }

    [Fact]
    public async Task SessionsAreListedAndEndWithThePassword()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var phone = await registry.SignUpAsync("ana");
        registry.Clock.Advance(TimeSpan.FromMinutes(1));
        using var laptop = registry.OpenBrowser();
        await Browser.SucceedAsync(laptop.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password }));
        using var bea = await registry.SignUpAsync("bea");
        var sessions = (await laptop.GetJsonAsync("api/v1/account/sessions")).EnumerateArray().ToArray();
        Assert.Equal([true, false], sessions.Select(static session => session.GetProperty("current").GetBoolean()));
        Assert.All(sessions, static session => Assert.Equal(14, (session.GetProperty("expiresAt").GetDateTimeOffset() - session.GetProperty("createdAt").GetDateTimeOffset()).TotalDays));
        var id = sessions[1].GetProperty("id").GetString()!;

        await RegistryFixture.AssertProblemAsync(HttpStatusCode.NotFound, "not_found", await EndAsync(bea, id, null));
        registry.Clock.Advance(TimeSpan.FromMinutes(11));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "password_required", await EndAsync(laptop, id, null));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_credentials", await EndAsync(laptop, id, "wrong-password"));
        await phone.GetJsonAsync("api/v1/auth/me");
        await Browser.SucceedAsync(EndAsync(laptop, id, RegistryFixture.Password));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await phone.GetAsync("api/v1/auth/me"));
        Assert.Single((await laptop.GetJsonAsync("api/v1/account/sessions")).EnumerateArray());
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.NotFound, "not_found", await EndAsync(laptop, id, null));

        // One that nobody ended is not listed either once it expires.
        registry.Clock.Advance(TimeSpan.FromDays(15));
        await Browser.SucceedAsync(phone.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password }));
        Assert.True(Assert.Single((await phone.GetJsonAsync("api/v1/account/sessions")).EnumerateArray()).GetProperty("current").GetBoolean());

        static Task<HttpResponseMessage> EndAsync(Browser browser, string id, string? password) =>
            browser.PostAsync($"api/v1/account/sessions/{id}/end", new { password });
    }

    [Fact]
    public async Task ASignInEndsTheSessionThatTheRequestHad()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var browser = await registry.SignUpAsync("ana");
        using var copy = CopyOfTheCookie();
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "invalid_credentials", await SignInAsync("ana", "wrong-password"));
        await copy.GetJsonAsync("api/v1/auth/me");
        await Browser.SucceedAsync(SignInAsync("ana", RegistryFixture.Password));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await copy.GetAsync("api/v1/auth/me"));
        Assert.Single((await browser.GetJsonAsync("api/v1/account/sessions")).EnumerateArray());

        // Also when somebody else signs in from the same browser.
        using var bea = await registry.SignUpAsync("bea");
        using var second = CopyOfTheCookie();
        await Browser.SucceedAsync(SignInAsync("bea", RegistryFixture.Password));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await second.GetAsync("api/v1/auth/me"));
        await bea.GetJsonAsync("api/v1/auth/me");

        Task<HttpResponseMessage> SignInAsync(string login, string password) => browser.PostAsync("api/v1/auth/login", new { login, password });

        Browser CopyOfTheCookie()
        {
            var other = registry.OpenBrowser();
            other.Cookies.Add(registry.Address, new Cookie("vela-session", browser.Cookies.GetCookies(registry.Address)["vela-session"]!.Value));
            return other;
        }
    }

    [Fact]
    public async Task OneSessionTooManyEndsTheOldest()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var first = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        var guard = registry.Services.GetRequiredService<RequestGuard>();
        var proven = await registry.Services.GetRequiredService<AccountService>().SignInAsync(
            new LoginRequest("ana", RegistryFixture.Password, null), network: 1, CancellationToken.None);
        for (var count = 2; count < RequestGuard.MaxSessions; count++)
        {
            registry.Clock.Advance(TimeSpan.FromSeconds(1));
            await guard.SignInAsync(new DefaultHttpContext(), proven);
        }

        // The second sign-in of the same browser replaces its session, so it is not one more.
        using var last = registry.OpenBrowser();
        for (var time = 0; time < 2; time++)
        {
            registry.Clock.Advance(TimeSpan.FromSeconds(1));
            await Browser.SucceedAsync(last.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password }));
            Assert.Equal(RequestGuard.MaxSessions, (await first.GetJsonAsync("api/v1/account/sessions")).GetArrayLength());
        }

        Assert.Equal("ana", Assert.Single(await guard.SignInAsync(new DefaultHttpContext(), proven)).Handle);
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await first.GetAsync("api/v1/auth/me"));
        await bea.GetJsonAsync("api/v1/auth/me");
    }

    [Theory]
    [InlineData("a", "ana@example.test", "correct-horse", "invalid_handle")]
    [InlineData("1ana", "ana@example.test", "correct-horse", "invalid_handle")]
    [InlineData("ana--b", "ana@example.test", "correct-horse", "invalid_handle")]
    [InlineData("admin", "ana@example.test", "correct-horse", "invalid_handle")]
    [InlineData("ana", "not-an-address", "correct-horse", "invalid_email")]
    [InlineData("ana", "Ana <ana@example.test>", "correct-horse", "invalid_email")]
    [InlineData("ana", "ana@example.test", "short", "weak_password")]
    [InlineData("ana", "ana@example.test", "aaaaaaaaaaaaaaa", "weak_password")]
    [InlineData("ana", "ana@example.test", "ana@example.test", "weak_password")]
    [InlineData("ana", "ana@example.test", "password123", "weak_password")]
    [InlineData("ana", "ana@example.test", "QwertyUiop", "weak_password")]
    [InlineData("ana", "ana@example.test", "#1Princess", "weak_password")]
    [InlineData("ana", "ana@example.test", "velapackages", "weak_password")]
    [InlineData("ana", "ana@example.test", "Vela-Registry-2026", "weak_password")]
    [InlineData("grace-hopper", "g.hopper@example.test", "grace-hopper-1906", "weak_password")]
    [InlineData("grace", "g.hopper@example.test", "g.hopper1906!", "weak_password")]
    public async Task RegistrationValidatesItsFields(string handle, string email, string password, string code)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var browser = registry.OpenBrowser();
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, code, await browser.PostAsync("api/v1/auth/register", new { handle, email, password }));
    }

    [Fact]
    public async Task EveryWayToSetAPasswordRefusesACommonOne()
    {
        await using var registry = await RegistryFixture.CreateAsync(("Name", "Acme Modules"));
        using var ana = await registry.SignUpAsync("ana");
        var accounts = registry.Services.GetRequiredService<AccountService>();
        foreach (var password in new[] { "password123", "acme-modules-1" })
        {
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "weak_password",
                await ana.PutAsync("api/v1/account/password", new { currentPassword = RegistryFixture.Password, newPassword = password }));
            Assert.Equal("weak_password", (await Assert.ThrowsAsync<RegistryProblem>(
                () => accounts.ResetPasswordAsync("ana", password, disableTwoFactor: false, CancellationToken.None))).Code);
            Assert.Equal("weak_password", (await Assert.ThrowsAsync<RegistryProblem>(
                () => accounts.CreateAsync("operator", "operator@example.test", password, isAdmin: true, CancellationToken.None))).Code);
        }

        // A known word does no harm next to enough other characters, and none of the composition rules of other sites apply.
        foreach (var password in new[] { "ana likes long passwords", "vela 8391027465", "contraseña muy larga" })
        {
            await accounts.ResetPasswordAsync("ana", password, disableTwoFactor: false, CancellationToken.None);
        }
    }

    [Fact]
    public async Task RegistrationCanBeClosedAndReportsConflictsNeutrally()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var other = registry.OpenBrowser();
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "handle_taken",
            await other.PostAsync("api/v1/auth/register", new { handle = "ANA", email = "x@example.test", password = RegistryFixture.Password }));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "account_unavailable",
            await other.PostAsync("api/v1/auth/register", new { handle = "bea", email = "ANA@example.test", password = RegistryFixture.Password }));

        await registry.RestartAsync(("Registration", null));
        Assert.Equal("closed", (await registry.GetJsonAsync("api/v1/site")).GetProperty("registration").GetString());
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "registration_closed",
            await other.PostAsync("api/v1/auth/register", new { handle = "bea", email = "bea@example.test", password = RegistryFixture.Password }));
    }

    [Fact]
    public async Task SignInDoesNotRevealWhichAccountsExist()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var browser = registry.OpenBrowser();
        var details = new List<string>();
        foreach (var login in new[] { "ana", "ana@example.test", "nobody", "nobody@example.test" })
        {
            using var response = await browser.PostAsync("api/v1/auth/login", new { login, password = "wrong-password" });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            details.Add(problem.GetProperty("code").GetString() + problem.GetProperty("detail").GetString());
        }

        Assert.Single(details.Distinct());
        await Browser.SucceedAsync(browser.PostAsync("api/v1/auth/login", new { login = "ANA@example.test", password = RegistryFixture.Password }));
    }

    [Fact]
    public async Task RepeatedFailuresBlockAnAccountForAWhile()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        using var browser = registry.OpenBrowser();
        foreach (var login in new[] { "ana", "nobody" })
        {
            for (var attempt = 0; attempt < 10; attempt++)
            {
                await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "invalid_credentials",
                    await browser.PostAsync("api/v1/auth/login", new { login, password = "wrong-password" }));
            }

            using var blocked = await browser.PostAsync("api/v1/auth/login", new { login, password = RegistryFixture.Password });
            Assert.NotNull(blocked.Headers.RetryAfter);
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.TooManyRequests, "rate_limited", blocked);
        }

        await Browser.SucceedAsync(browser.PostAsync("api/v1/auth/login", new { login = "bea", password = RegistryFixture.Password }));
        registry.Clock.Advance(TimeSpan.FromMinutes(16));
        await Browser.SucceedAsync(browser.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password }));
    }

    [Fact]
    public async Task FailuresOfOneNetworkDoNotBlockTheOwnerNorLinkHandleAndEmail()
    {
        await using var registry = await RegistryFixture.CreateAsync(("TrustedProxies", "127.0.0.1"));
        using var ana = await registry.SignUpAsync("ana");
        const string Attacker = "198.51.100.1";
        await FailAsync("ana", Attacker, 10);
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.TooManyRequests, "rate_limited", await SignInAsync("ana", RegistryFixture.Password, Attacker));

        // The email of the same account answers as if the handle had never been tried.
        await FailAsync("ana@example.test", Attacker, 1);
        using var owner = await SignInAsync("ana", RegistryFixture.Password, "203.0.113.9");
        Assert.Equal(HttpStatusCode.OK, owner.StatusCode);
        await Browser.SucceedAsync(ana.PutAsync("api/v1/account/password", new { currentPassword = RegistryFixture.Password, newPassword = "another-good-one" }));

        // From many networks the limit is ten times higher, and an unknown account behaves in the same way.
        var throttle = registry.Services.GetRequiredService<FailureThrottle>();
        foreach (var (login, counted) in new[] { ("ana", 10), ("nobody", 0) })
        {
            for (var attempt = counted; attempt < 99; attempt++)
            {
                throttle.Fail(FailureCounter.SignInAnywhere(login));
            }

            await FailAsync(login, "203.0.113.10", 1);
            using var blocked = await SignInAsync(login, "another-good-one", "203.0.113.11");
            Assert.InRange(blocked.Headers.RetryAfter!.Delta!.Value, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(15));
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.TooManyRequests, "rate_limited", blocked);
        }

        // Somebody who is signed in is not affected, and the block ends by itself.
        await Browser.SucceedAsync(ana.PutAsync("api/v1/account/password", new { currentPassword = "another-good-one", newPassword = "yet-another-one" }));
        registry.Clock.Advance(TimeSpan.FromMinutes(16));
        using var later = await SignInAsync("ana", "yet-another-one", Attacker);
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);

        async Task FailAsync(string login, string client, int times)
        {
            for (var attempt = 0; attempt < times; attempt++)
            {
                await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "invalid_credentials", await SignInAsync(login, "wrong-password", client));
            }
        }

        Task<HttpResponseMessage> SignInAsync(string login, string password, string client) =>
            SendForwardedAsync(registry, new { login, password }, "login", client);
    }

    [Fact]
    public async Task TwoFactorCodesKeepTheStrictLimitFromEveryNetwork()
    {
        await using var registry = await RegistryFixture.CreateAsync(("TrustedProxies", "127.0.0.1"));
        using var ana = await registry.SignUpAsync("ana");
        var secret = DecodeBase32((await ana.PostJsonAsync("api/v1/account/two-factor/setup")).GetProperty("secret").GetString()!);
        await Browser.SucceedAsync(ana.PostAsync("api/v1/account/two-factor/enable", new { code = Code(registry, secret) }));
        registry.Clock.Advance(TimeSpan.FromMinutes(1));
        for (var attempt = 0; attempt < 10; attempt++)
        {
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "invalid_code", await SignInAsync("wrong!", "198.51.100." + attempt));
        }

        await RegistryFixture.AssertProblemAsync(HttpStatusCode.TooManyRequests, "rate_limited", await SignInAsync(Code(registry, secret), "203.0.113.9"));
        registry.Clock.Advance(TimeSpan.FromMinutes(16));
        using var accepted = await SignInAsync(Code(registry, secret), "203.0.113.9");
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);

        Task<HttpResponseMessage> SignInAsync(string code, string client) =>
            SendForwardedAsync(registry, new { login = "ana", password = RegistryFixture.Password, code }, "login", client);
    }

    [Fact]
    public void InventedNamesDoNotResetTheCounterUnderAttack()
    {
        var throttle = new FailureThrottle(new TestClock());
        var target = FailureCounter.SignIn("ana", 1);
        for (var attempt = 0; attempt < target.Limit; attempt++)
        {
            throttle.Fail(target);
        }

        for (var index = 0; index < FailureThrottle.MaxEntries * 2; index++)
        {
            throttle.Fail(FailureCounter.SignIn("invented" + index, 1));
        }

        Assert.Equal("rate_limited", Assert.Throws<RegistryProblem>(() => throttle.EnsureAllowed(target)).Code);
        throttle.EnsureAllowed(FailureCounter.SignIn("ana", 2));
    }

    [Theory]
    [InlineData(null, "1")]
    [InlineData("https://attacker.test", "1")]
    [InlineData("null", "1")]
    [InlineData("same", null)]
    [InlineData("same", "0")]
    public async Task CrossSiteWritesAreRejected(string? origin, string? header)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        ana.Origin = origin == "same" ? ana.Origin : origin;
        ana.RequestHeader = header;
        (HttpMethod Method, string Path)[] writes =
        [
            (HttpMethod.Post, "api/v1/auth/login"), (HttpMethod.Post, "api/v1/auth/register"), (HttpMethod.Post, "api/v1/auth/logout"),
            (HttpMethod.Put, "api/v1/account/profile"), (HttpMethod.Put, "api/v1/account/password"), (HttpMethod.Post, "api/v1/account/api-keys"),
            (HttpMethod.Post, "api/v1/account/two-factor/setup"), (HttpMethod.Post, "api/v1/account/two-factor/enable"),
            (HttpMethod.Post, "api/v1/account/two-factor/disable"), (HttpMethod.Post, "api/v1/account/sessions/x/end"),
            (HttpMethod.Delete, "api/v1/account/api-keys/x"), (HttpMethod.Post, "api/v1/account/invitations/x/accept"),
            (HttpMethod.Put, "api/v1/packages/x/1.0.0/listing"), (HttpMethod.Put, "api/v1/packages/x/1.0.0/deprecation"),
            (HttpMethod.Post, "api/v1/packages/x/owners"), (HttpMethod.Delete, "api/v1/packages/x/owners/y"), (HttpMethod.Post, "api/v1/packages/x/report"),
            (HttpMethod.Post, "api/v1/admin/prefixes"), (HttpMethod.Delete, "api/v1/admin/prefixes/x"), (HttpMethod.Put, "api/v2/package")
        ];
        foreach (var (method, path) in writes)
        {
            using var body = method == HttpMethod.Delete ? null : new StringContent("{}", Encoding.UTF8, "application/json");
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "csrf_rejected", await ana.SendAsync(method, path, body));
        }
    }

    [Fact]
    public async Task EveryAccountRouteNeedsASession()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var browser = registry.OpenBrowser();
        foreach (var path in new[] { "auth/me", "account/packages", "account/api-keys", "account/sessions", "account/invitations", "admin/prefixes", "admin/reports" })
        {
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await browser.GetAsync("api/v1/" + path));
        }

        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await browser.PutAsync("api/v1/account/profile", new { }));
    }

    [Fact]
    public async Task CredentialsNeedHttpsAndForwardedHeadersCountOnlyFromTheProxy()
    {
        await using var registry = await RegistryFixture.CreateAsync(("PublicUrl", "https://packages.example.test"));
        using var browser = registry.OpenBrowser();
        browser.Origin = "https://packages.example.test";
        var account = new { handle = "ana", email = "ana@example.test", password = RegistryFixture.Password };
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "https_required", await browser.PostAsync("api/v1/auth/register", account));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "https_required", await registry.PushAsync([1], "vela_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"));

        using var spoofed = await SendForwardedAsync(registry, account);
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "https_required", spoofed);
        await registry.RestartAsync(("TrustedProxies", "127.0.0.0/8, ::1"));
        using var accepted = await SendForwardedAsync(registry, account);
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        var cookie = Assert.Single(accepted.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("__Host-vela-session=", cookie, StringComparison.Ordinal);
        foreach (var attribute in new[] { "secure", "httponly", "samesite=strict", "path=/" })
        {
            Assert.Contains(attribute, cookie, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task RateLimitsAnswer429WithRetryAfterAndSeparateClients()
    {
        await using var registry = await RegistryFixture.CreateAsync(("AuthRequestsPerMinute", "3"), ("TrustedProxies", "127.0.0.1"));
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var response = await SendForwardedAsync(registry, new { login = "x" + attempt, password = "wrong-password" }, "login", "2001:db8::1");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        // The rest of the same /64 network is the same subscriber.
        using var limited = await SendForwardedAsync(registry, new { login = "y", password = "wrong-password" }, "login", "2001:db8::ffff");
        Assert.NotNull(limited.Headers.RetryAfter);
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.TooManyRequests, "rate_limited", limited);
        using var neighbour = await SendForwardedAsync(registry, new { login = "z", password = "wrong-password" }, "login", "2001:db8:0:1::1");
        Assert.Equal(HttpStatusCode.Unauthorized, neighbour.StatusCode);
        using var health = await registry.Client.GetAsync("health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task ProfileIsValidatedAndPublic()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        await Browser.SucceedAsync(ana.PutAsync("api/v1/account/profile", new { displayName = " Ana ", bio = "Hello", website = "https://example.test" }));
        var owner = await registry.GetJsonAsync("api/v1/owners/ANA");
        Assert.Equal("Ana", owner.GetProperty("displayName").GetString());
        Assert.Equal(0, owner.GetProperty("packages").GetInt64());
        Assert.False(owner.TryGetProperty("email", out _));
        foreach (var website in new[] { "javascript:alert(1)", "example.test" })
        {
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_request", await ana.PutAsync("api/v1/account/profile", new { website }));
        }
    }

    [Fact]
    public async Task ChangingThePasswordEndsOtherSessions()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var laptop = await registry.SignUpAsync("ana");
        using var phone = registry.OpenBrowser();
        await Browser.SucceedAsync(phone.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password }));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_credentials",
            await laptop.PutAsync("api/v1/account/password", new { currentPassword = "wrong-password", newPassword = "another-good-one" }));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "weak_password",
            await laptop.PutAsync("api/v1/account/password", new { currentPassword = RegistryFixture.Password, newPassword = "short" }));
        await Browser.SucceedAsync(laptop.PutAsync("api/v1/account/password", new { currentPassword = RegistryFixture.Password, newPassword = "another-good-one" }));
        await laptop.GetJsonAsync("api/v1/auth/me");
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await phone.GetAsync("api/v1/auth/me"));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "invalid_credentials",
            await phone.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password }));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ChangingThePasswordDeletesApiKeysUnlessRefused(bool? revokeApiKeys, bool keyWorks)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_credentials",
            await ana.PutAsync("api/v1/account/password", new { currentPassword = "wrong-password", newPassword = "another-good-one", revokeApiKeys }));
        Assert.Single((await ana.GetJsonAsync("api/v1/account/api-keys")).EnumerateArray());
        await Browser.SucceedAsync(
            ana.PutAsync("api/v1/account/password", new { currentPassword = RegistryFixture.Password, newPassword = "another-good-one", revokeApiKeys }));
        using var push = await registry.PushAsync(TestArchive.Create(), key);
        Assert.Equal(keyWorks ? HttpStatusCode.Created : HttpStatusCode.Unauthorized, push.StatusCode);
    }

    [Fact]
    public async Task AnOldSessionNeedsThePasswordToCreateAnApiKey()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        await ana.CreateKeyAsync();
        registry.Clock.Advance(TimeSpan.FromMinutes(11));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "password_required", await CreateAsync(null));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_credentials", await CreateAsync("wrong-password"));
        Assert.Single((await ana.GetJsonAsync("api/v1/account/api-keys")).EnumerateArray());

        // The password confirms the session, so the next key does not ask again.
        await Browser.SucceedAsync(CreateAsync(RegistryFixture.Password));
        await Browser.SucceedAsync(CreateAsync(null));
        registry.Clock.Advance(TimeSpan.FromMinutes(11));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "password_required", await CreateAsync(null));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_request", await CreateAsync(null, name: ""));

        Task<HttpResponseMessage> CreateAsync(string? password, string name = "ci") =>
            ana.PostAsync("api/v1/account/api-keys", new { name, scopes = ApiKeyGrant.AllScopes, pattern = "*", expiresInDays = 1, password });
    }

    [Fact]
    public async Task TypingThePasswordGivesTheSessionANewToken()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var phone = registry.OpenBrowser();
        await Browser.SucceedAsync(phone.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password }));

        // Without the password nothing new is open, so the token stays.
        using var copy = Copy();
        await ana.CreateKeyAsync();
        await copy.GetJsonAsync("api/v1/auth/me");

        registry.Clock.Advance(TimeSpan.FromMinutes(11));
        await Browser.SucceedAsync(ana.PostAsync(
            "api/v1/account/api-keys", new { name = "ci", scopes = ApiKeyGrant.AllScopes, pattern = "*", expiresInDays = 1, password = RegistryFixture.Password }));
        await AssertOnlyAnaAsync(copy);

        registry.Clock.Advance(TimeSpan.FromMinutes(11));
        using var second = Copy();
        await Browser.SucceedAsync(EndAsync(current: false));
        await AssertOnlyAnaAsync(second);
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await phone.GetAsync("api/v1/auth/me"));

        registry.Clock.Advance(TimeSpan.FromMinutes(11));
        using (var ended = await EndAsync(current: true))
        {
            Assert.Equal(HttpStatusCode.NoContent, ended.StatusCode);
            Assert.False(ended.Headers.Contains("Set-Cookie"));
        }

        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await ana.GetAsync("api/v1/auth/me"));
        Assert.Equal(0, registry.Services.GetRequiredService<RegistryDatabase>().Read(static session => session.Number("SELECT count(*) FROM sessions")));

        Browser Copy()
        {
            var browser = registry.OpenBrowser();
            browser.Cookies.Add(registry.Address, new Cookie("vela-session", ana.Cookies.GetCookies(registry.Address)["vela-session"]!.Value));
            return browser;
        }

        async Task<HttpResponseMessage> EndAsync(bool current)
        {
            var id = (await ana.GetJsonAsync("api/v1/account/sessions")).EnumerateArray().Single(session => session.GetProperty("current").GetBoolean() == current)
                .GetProperty("id").GetString();
            return await ana.PostAsync($"api/v1/account/sessions/{id}/end", new { password = RegistryFixture.Password });
        }

        async Task AssertOnlyAnaAsync(Browser stolen)
        {
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await stolen.GetAsync("api/v1/auth/me"));

            // The new token keeps what the password opened.
            await ana.CreateKeyAsync();
        }
    }

    [Fact]
    public async Task TwoFactorSignInAcceptsEachCodeOnce()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var setup = await ana.PostJsonAsync("api/v1/account/two-factor/setup");
        var secret = DecodeBase32(setup.GetProperty("secret").GetString()!);
        Assert.StartsWith("otpauth://totp/Vela%20Packages:ana?secret=", setup.GetProperty("otpauthUri").GetString(), StringComparison.Ordinal);
        Assert.False((await ana.GetJsonAsync("api/v1/auth/me")).GetProperty("twoFactorEnabled").GetBoolean());
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_code", await ana.PostAsync("api/v1/account/two-factor/enable", new { code = "abc" }));
        var first = Code(registry, secret);
        var recovery = (await ana.PostJsonAsync("api/v1/account/two-factor/enable", new { code = first })).GetProperty("recoveryCodes")
            .EnumerateArray().Select(static item => item.GetString()!).ToArray();
        Assert.Equal(10, recovery.Distinct().Count());

        // 140 bits: only a fast hash of each code is stored, so nobody may be able to try them all.
        Assert.All(recovery, static code => Assert.Matches("^[a-z2-7]{4}(-[a-z2-7]{4}){6}$", code));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "conflict", await ana.PostAsync("api/v1/account/two-factor/setup"));

        using var browser = registry.OpenBrowser();
        Task<HttpResponseMessage> SignIn(string? code) => browser.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password, code });
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "two_factor_required", await SignIn(null));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "invalid_code", await SignIn(first));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "invalid_credentials",
            await browser.PostAsync("api/v1/auth/login", new { login = "ana", password = "wrong-password", code = recovery[0] }));

        registry.Clock.Advance(TimeSpan.FromMinutes(2));
        var second = Code(registry, secret);
        await Browser.SucceedAsync(SignIn(second));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "invalid_code", await SignIn(second));
        await Browser.SucceedAsync(SignIn(recovery[0].ToUpperInvariant()));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "invalid_code", await SignIn(recovery[0]));

        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_code",
            await ana.PostAsync("api/v1/account/two-factor/disable", new { password = RegistryFixture.Password, code = "000000" }));

        // As somebody can copy it from paper.
        var spaced = recovery[1].Replace("-", " - ", StringComparison.Ordinal);
        await Browser.SucceedAsync(ana.PostAsync("api/v1/account/two-factor/disable", new { password = RegistryFixture.Password, code = spaced }));
        await Browser.SucceedAsync(SignIn(null));
    }

    [Fact]
    public async Task ARecoveryCodeOfAnOlderVersionStillWorksOnce()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        await EnableTwoFactorAsync(registry, ana);
        await registry.Services.GetRequiredService<RegistryDatabase>().WriteAsync(static session => session.Execute(
            "INSERT INTO recovery_codes(user_id, hash) SELECT id, $hash FROM users WHERE handle = 'ana'", ("$hash", Secrets.Hash("abcde23456"))));
        await Browser.SucceedAsync(SignInAsync());
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "invalid_code", await SignInAsync());

        Task<HttpResponseMessage> SignInAsync() =>
            ana.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password, code = "ABCDE-23456" });
    }

    [Fact]
    public async Task ASignInEncryptsTheSecretOfTheSecondFactorWithTheCurrentKey()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var secret = await EnableTwoFactorAsync(registry, ana);
        var first = Stored();
        await SignInAsync();
        Assert.Equal(first, Stored());

        var key = await ReplaceProtectionKeyAsync(registry);
        registry.Clock.Advance(TimeSpan.FromMinutes(1));
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.Unauthorized, "invalid_code", await ana.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password, code = "000000" }));
        Assert.Equal(first, Stored());
        await SignInAsync();
        var second = Stored();
        Assert.NotEqual(first, second);

        Assert.Equal(key, KeyOf(Convert.FromBase64String(second)));
        await SignInAsync();
        Assert.Equal(second, Stored());

        async Task SignInAsync()
        {
            registry.Clock.Advance(TimeSpan.FromMinutes(1));
            await Browser.SucceedAsync(ana.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password, code = Code(registry, secret) }));
        }

        string Stored() => registry.Services.GetRequiredService<RegistryDatabase>().Read(
            static session => session.First("SELECT totp_secret FROM users WHERE handle = 'ana'", static reader => reader.GetString(0)))!;
    }

    [Fact]
    public async Task TheSetupOfTheSecondFactorEndsAlsoWhenTheKeyChangesInTheMiddle()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var secret = DecodeBase32((await ana.PostJsonAsync("api/v1/account/two-factor/setup")).GetProperty("secret").GetString()!);
        await ReplaceProtectionKeyAsync(registry);
        await Browser.SucceedAsync(ana.PostAsync("api/v1/account/two-factor/enable", new { code = Code(registry, secret) }));
        Assert.True((await ana.GetJsonAsync("api/v1/auth/me")).GetProperty("twoFactorEnabled").GetBoolean());
    }

    [Fact]
    public async Task ThePasswordOfAChangeOfCredentialsCountsForTheNextTenMinutes()
    {
        const string Changed = "another long password";
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        registry.Clock.Advance(TimeSpan.FromMinutes(11));
        await Browser.SucceedAsync(ana.PutAsync("api/v1/account/password", new { currentPassword = RegistryFixture.Password, newPassword = Changed }));
        await ana.CreateKeyAsync();

        var secret = await EnableTwoFactorAsync(registry, ana);
        registry.Clock.Advance(TimeSpan.FromMinutes(11));
        await Browser.SucceedAsync(ana.PostAsync("api/v1/account/two-factor/disable", new { password = Changed, code = Code(registry, secret) }));
        await ana.CreateKeyAsync();
    }

    [Fact]
    public async Task ASignInStoresThePasswordWithTheCurrentNumberOfIterations()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var weak = new PasswordHasher<object>(Options.Create(new PasswordHasherOptions { IterationCount = 1_000 })).HashPassword(new object(), RegistryFixture.Password);
        var database = registry.Services.GetRequiredService<RegistryDatabase>();
        await database.WriteAsync(session => session.Execute("UPDATE users SET password_hash = $hash WHERE handle = 'ana'", ("$hash", weak)));
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.Unauthorized, "invalid_credentials", await ana.PostAsync("api/v1/auth/login", new { login = "ana", password = "wrong-password" }));
        Assert.Equal(1_000, Iterations());
        for (var use = 0; use < 2; use++)
        {
            await Browser.SucceedAsync(ana.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password }));
            Assert.Equal(210_000, Iterations());
        }

        // The format: a version, the function, the iterations.
        int Iterations() => System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(Convert.FromBase64String(database.Read(
            static session => session.First("SELECT password_hash FROM users WHERE handle = 'ana'", static reader => reader.GetString(0)))!).AsSpan(5));
    }

    [Fact]
    public async Task ChangingTwoFactorNeedsThePasswordAndEndsOtherSessions()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var laptop = await registry.SignUpAsync("ana");
        using var phone = registry.OpenBrowser();
        await Browser.SucceedAsync(phone.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password }));
        var secret = DecodeBase32((await laptop.PostJsonAsync("api/v1/account/two-factor/setup")).GetProperty("secret").GetString()!);
        registry.Clock.Advance(TimeSpan.FromMinutes(11));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "password_required", await EnableAsync(null));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_credentials", await EnableAsync("wrong-password"));
        Assert.False((await laptop.GetJsonAsync("api/v1/auth/me")).GetProperty("twoFactorEnabled").GetBoolean());
        await phone.GetJsonAsync("api/v1/auth/me");

        await Browser.SucceedAsync(EnableAsync(RegistryFixture.Password));
        Assert.True((await laptop.GetJsonAsync("api/v1/auth/me")).GetProperty("twoFactorEnabled").GetBoolean());
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await phone.GetAsync("api/v1/auth/me"));

        registry.Clock.Advance(TimeSpan.FromMinutes(1));
        await Browser.SucceedAsync(phone.PostAsync("api/v1/auth/login", new { login = "ana", password = RegistryFixture.Password, code = Code(registry, secret) }));
        registry.Clock.Advance(TimeSpan.FromMinutes(1));
        await Browser.SucceedAsync(laptop.PostAsync("api/v1/account/two-factor/disable", new { password = RegistryFixture.Password, code = Code(registry, secret) }));
        await laptop.GetJsonAsync("api/v1/auth/me");
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await phone.GetAsync("api/v1/auth/me"));

        Task<HttpResponseMessage> EnableAsync(string? password) =>
            laptop.PostAsync("api/v1/account/two-factor/enable", new { code = Code(registry, secret), password });
    }

    [Fact]
    public async Task AChangeWithoutThePasswordDoesNotGiveTenMinutesMore()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        registry.Clock.Advance(TimeSpan.FromMinutes(9));
        await EnableTwoFactorAsync(registry, ana);
        registry.Clock.Advance(TimeSpan.FromMinutes(2));
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.Forbidden, "password_required",
            await ana.PostAsync("api/v1/account/api-keys", new { name = "ci", scopes = ApiKeyGrant.AllScopes, pattern = "*", expiresInDays = 1 }));
    }

    [Fact]
    public async Task ASignInWithoutACodeDoesNotCountOnceTwoFactorStarts()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var secret = DecodeBase32((await ana.PostJsonAsync("api/v1/account/two-factor/setup")).GetProperty("secret").GetString()!);
        var proven = await registry.Services.GetRequiredService<AccountService>().SignInAsync(
            new LoginRequest("ana", RegistryFixture.Password, null), network: 1, CancellationToken.None);
        await Browser.SucceedAsync(ana.PostAsync("api/v1/account/two-factor/enable", new { code = Code(registry, secret) }));
        var guard = registry.Services.GetRequiredService<RequestGuard>();
        Assert.Equal("invalid_credentials", (await Assert.ThrowsAsync<RegistryProblem>(() => guard.SignInAsync(new DefaultHttpContext(), proven))).Code);
    }

    [Theory]
    [InlineData("", "push-new", "*", 30)]
    [InlineData("key", "everything", "*", 30)]
    [InlineData("key", null, "*", 30)]
    [InlineData("key", "push-new", "", 30)]
    [InlineData("key", "push-new", "acme/../*", 30)]
    [InlineData("key", "push-new", "*", 0)]
    [InlineData("key", "push-new", "*", 366)]
    public async Task ApiKeyRequestsAreValidated(string name, string? scope, string pattern, int days)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        string[]? scopes = scope is null ? null : [scope];
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.BadRequest, "invalid_request", await ana.PostAsync("api/v1/account/api-keys", new { name, scopes, pattern, expiresInDays = days }));
    }

    [Fact]
    public async Task KeysOfOtherAccountsAreInvisible()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        await ana.CreateKeyAsync();
        var id = Assert.Single((await ana.GetJsonAsync("api/v1/account/api-keys")).EnumerateArray()).GetProperty("id").GetString();
        Assert.Empty((await bea.GetJsonAsync("api/v1/account/api-keys")).EnumerateArray());
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.NotFound, "not_found", await bea.DeleteAsync("api/v1/account/api-keys/" + id));
    }

    /// <summary>Creates a key and waits until the server encrypts with it, because it loads the keys in the background.</summary>
    private static async Task<Guid> ReplaceProtectionKeyAsync(RegistryFixture registry)
    {
        var key = registry.Services.GetRequiredService<IKeyManager>().CreateNewKey(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(90));
        var protector = registry.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test");
        await PublicationTests.WaitUntilAsync(() => KeyOf(protector.Protect([1])) == key.KeyId);
        return key.KeyId;
    }

    /// <summary>Reads the identifier of the key, which follows the four bytes that every protected value starts with.</summary>
    private static Guid KeyOf(byte[] value) => new(value.AsSpan(4, 16));

    /// <summary>Turns two-factor authentication on and returns the secret of the authenticator app.</summary>
    private static async Task<byte[]> EnableTwoFactorAsync(RegistryFixture registry, Browser browser)
    {
        var secret = DecodeBase32((await browser.PostJsonAsync("api/v1/account/two-factor/setup")).GetProperty("secret").GetString()!);
        await Browser.SucceedAsync(browser.PostAsync("api/v1/account/two-factor/enable", new { code = Code(registry, secret) }));
        return secret;
    }

    internal static string Code(RegistryFixture registry, byte[] secret) => OneTimeCodes.Compute(secret, registry.Clock.GetUtcNow().ToUnixTimeSeconds() / 30);

    internal static byte[] DecodeBase32(string text)
    {
        var bits = string.Concat(text.Select(static character => Convert.ToString("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(character, StringComparison.Ordinal), 2).PadLeft(5, '0')));
        return Enumerable.Range(0, bits.Length / 8).Select(index => Convert.ToByte(bits.Substring(index * 8, 8), 2)).ToArray();
    }

    private static async Task<HttpResponseMessage> SendForwardedAsync(RegistryFixture registry, object body, string route = "register", string client = "203.0.113.7")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/" + route) { Content = System.Net.Http.Json.JsonContent.Create(body) };
        var publicUrl = (await registry.GetJsonAsync("api/v1/site")).GetProperty("publicUrl").GetString()!;
        request.Headers.Add("Origin", publicUrl);
        request.Headers.Add("X-Vela-Request", "1");
        request.Headers.Add("X-Forwarded-For", client);
        request.Headers.Add("X-Forwarded-Proto", "https");
        return await registry.Client.SendAsync(request);
    }
}
