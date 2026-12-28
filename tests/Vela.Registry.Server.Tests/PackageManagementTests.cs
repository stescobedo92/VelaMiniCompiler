using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Vela.Registry.Server.Tests;

public sealed class PackageManagementTests
{
    [Fact]
    public async Task OnlyOwnersPublishAndManageAPackage()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        await registry.PublishAsync(await ana.CreateKeyAsync(), "acme.demo");
        var key = await bea.CreateKeyAsync();
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "not_owner", await registry.PushAsync(TestArchive.Create(version: "2.0.0"), key));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "not_owner", await bea.PutAsync("api/v1/packages/acme.demo/1.0.0/listing", new { listed = false }));
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.Forbidden, "not_owner", await bea.PutAsync("api/v1/packages/acme.demo/1.0.0/deprecation", new { reason = "legacy" }));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "not_owner", await bea.PostAsync("api/v1/packages/acme.demo/owners", new { handle = "bea" }));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "not_owner", await bea.DeleteAsync("api/v1/packages/acme.demo/owners/ana"));
        Assert.True((await registry.GetJsonAsync("api/v1/packages/acme.demo")).GetProperty("listed").GetBoolean());
    }

    [Fact]
    public async Task OwnershipNeedsAnAcceptedInvitation()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        await registry.PublishAsync(await ana.CreateKeyAsync(), "acme.demo");
        var beaKey = await bea.CreateKeyAsync();

        await RegistryFixture.AssertProblemAsync(HttpStatusCode.NotFound, "not_found", await ana.PostAsync("api/v1/packages/acme.demo/owners", new { handle = "nobody" }));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "conflict", await ana.PostAsync("api/v1/packages/acme.demo/owners", new { handle = "ana" }));
        await Browser.SucceedAsync(ana.PostAsync("api/v1/packages/acme.demo/owners", new { handle = "BEA" }));
        var invitation = Assert.Single((await bea.GetJsonAsync("api/v1/account/invitations")).EnumerateArray());
        Assert.Equal("acme.demo", invitation.GetProperty("packageId").GetString());
        Assert.Equal("ana", invitation.GetProperty("invitedBy").GetString());
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "not_owner", await registry.PushAsync(TestArchive.Create(version: "1.1.0"), beaKey));

        await Browser.SucceedAsync(bea.PostAsync("api/v1/account/invitations/acme.demo/decline"));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.NotFound, "not_found", await bea.PostAsync("api/v1/account/invitations/acme.demo/accept"));
        await Browser.SucceedAsync(ana.PostAsync("api/v1/packages/acme.demo/owners", new { handle = "bea" }));
        await Browser.SucceedAsync(bea.PostAsync("api/v1/account/invitations/acme.demo/accept"));
        await registry.PublishAsync(beaKey, "acme.demo", "1.1.0");
        Assert.Equal(["ana", "bea"], (await registry.GetJsonAsync("api/v1/packages/acme.demo/owners")).EnumerateArray().Select(static item => item.GetProperty("handle").GetString()));
        Assert.Equal(1, (await registry.GetJsonAsync("api/v1/packages?q=owner:bea")).GetProperty("total").GetInt64());

        await Browser.SucceedAsync(bea.DeleteAsync("api/v1/packages/acme.demo/owners/ana"));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "last_owner", await bea.DeleteAsync("api/v1/packages/acme.demo/owners/bea"));
        Assert.Equal(0, (await registry.GetJsonAsync("api/v1/packages?q=owner:ana")).GetProperty("total").GetInt64());
        Assert.Equal("bea", Assert.Single((await registry.GetJsonAsync("api/v1/packages/acme.demo/owners")).EnumerateArray()).GetProperty("handle").GetString());
    }

    [Fact]
    public async Task RemovingAnOwnerWithdrawsTheInvitationsThatTheySent()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        using var cai = await registry.SignUpAsync("cai");
        using var dan = await registry.SignUpAsync("dan");
        const string Invitations = "api/v1/packages/acme.demo/invitations";
        await registry.PublishAsync(await ana.CreateKeyAsync(), "acme.demo");
        await Browser.SucceedAsync(ana.PostAsync("api/v1/packages/acme.demo/owners", new { handle = "bea" }));
        await Browser.SucceedAsync(bea.PostAsync("api/v1/account/invitations/acme.demo/accept"));
        await Browser.SucceedAsync(bea.PostAsync("api/v1/packages/acme.demo/owners", new { handle = "cai" }));
        await Browser.SucceedAsync(ana.PostAsync("api/v1/packages/acme.demo/owners", new { handle = "dan" }));
        Assert.Equal(["cai by bea", "dan by ana"], await PendingAsync());
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "not_owner", await cai.GetAsync(Invitations));
        using (var anonymous = registry.OpenBrowser())
        {
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await anonymous.GetAsync(Invitations));
        }

        await Browser.SucceedAsync(ana.DeleteAsync("api/v1/packages/acme.demo/owners/bea"));
        Assert.Equal(["dan by ana"], await PendingAsync());
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.NotFound, "not_found", await cai.PostAsync("api/v1/account/invitations/acme.demo/accept"));

        await Browser.SucceedAsync(ana.DeleteAsync("api/v1/packages/acme.demo/owners/dan"));
        Assert.Empty(await PendingAsync());
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.NotFound, "not_found", await dan.PostAsync("api/v1/account/invitations/acme.demo/accept"));
        Assert.Equal("ana", Assert.Single((await registry.GetJsonAsync("api/v1/packages/acme.demo/owners")).EnumerateArray()).GetProperty("handle").GetString());

        async Task<IEnumerable<string>> PendingAsync() => (await ana.GetJsonAsync(Invitations)).EnumerateArray()
            .Select(static item => $"{item.GetProperty("handle").GetString()} by {item.GetProperty("invitedBy").GetString()}").Order();
    }

    [Fact]
    public async Task ListingAcceptsAKeyWithTheUnlistScope()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        await registry.PublishAsync(await ana.CreateKeyAsync(), "acme.demo");
        var push = await ana.CreateKeyAsync(scopes: "push-version");
        var unlist = await ana.CreateKeyAsync("acme.*", scopes: "unlist");
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "scope", await SetListedAsync(registry, push));
        using var response = await SetListedAsync(registry, unlist);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var detail = await registry.GetJsonAsync("api/v1/packages/acme.demo");
        Assert.False(detail.GetProperty("listed").GetBoolean());
        Assert.Equal(0, (await registry.GetJsonAsync("api/v1/packages?q=demo")).GetProperty("total").GetInt64());
        var mine = await ana.GetJsonAsync("api/v1/account/packages");
        Assert.False(Assert.Single(mine.GetProperty("items").EnumerateArray()).GetProperty("listed").GetBoolean());
    }

    [Fact]
    public async Task DeprecationIsValidatedShownAndRemoved()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        await registry.PublishAsync(key, "acme.demo");
        await registry.PublishAsync(key, "acme.next");
        const string Path = "api/v1/packages/acme.demo/1.0.0/deprecation";
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_request", await ana.PutAsync(Path, new { reason = "boring" }));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_request", await ana.PutAsync(Path, new { reason = "legacy", alternateId = "acme.missing" }));
        await Browser.SucceedAsync(ana.PutAsync(Path, new { reason = "legacy", message = "Use the new one", alternateId = "Acme.Next" }));
        var detail = await registry.GetJsonAsync("api/v1/packages/acme.demo");
        Assert.True(detail.GetProperty("deprecated").GetBoolean());
        Assert.Equal("acme.next", detail.GetProperty("latest").GetProperty("deprecation").GetProperty("alternateId").GetString());
        await Browser.SucceedAsync(ana.PutAsync(Path, null));
        Assert.Equal(JsonValueKind.Null, (await registry.GetJsonAsync("api/v1/packages/acme.demo/1.0.0")).GetProperty("deprecation").ValueKind);
    }

    [Theory]
    [InlineData("acme", "acme")]
    [InlineData("acme-http_client", "acme.http.client")]
    [InlineData("acme.-_http--client", "acme.http.client")]
    [InlineData("acme.http-_", "acme.http")]
    public void NamesFoldToTheirCommonForm(string name, string expected) => Assert.Equal(expected, SimilarNames.Fold(name));

    [Fact]
    public async Task ANewIdCannotDifferFromAnotherOnlyInItsSeparators()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        var (anaKey, beaKey) = (await ana.CreateKeyAsync(), await bea.CreateKeyAsync());
        await registry.PublishAsync(anaKey, "acme.http-client");
        foreach (var name in new[] { "acme-http-client", "acme_http.client", "acme.http--client", "acme.http.client_" })
        {
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "name_too_similar", await registry.PushAsync(TestArchive.Create(name), beaKey));
        }

        // The rule is about new ids that match, whoever publishes them.
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "name_too_similar", await registry.PushAsync(TestArchive.Create("acme-http-client"), anaKey));
        await registry.PublishAsync(anaKey, "acme.http-client", "1.1.0");
        await registry.PublishAsync(beaKey, "acme.httpclient");

        // The name of a removed package stays blocked, and so do the similar ones.
        await registry.CommandAsync("remove-package", "acme.http-client", "--yes");
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "name_too_similar", await registry.PushAsync(TestArchive.Create("acme-http-client"), beaKey));
    }

    [Fact]
    public async Task OfTwoSimilarIdsPublishedTogetherOnlyOneIsAccepted()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        var keys = new[] { await ana.CreateKeyAsync(), await bea.CreateKeyAsync() };
        for (var round = 0; round < 5; round++)
        {
            var name = $"acme{round}";
            var responses = await Task.WhenAll(
                registry.PushAsync(TestArchive.Create(name + ".demo"), keys[0]), registry.PushAsync(TestArchive.Create(name + "-demo"), keys[1]));
            Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], responses.Select(static response => response.StatusCode).Order());
            Array.ForEach(responses, static response => response.Dispose());
        }
    }

    [Fact]
    public async Task AnImportCanAddSimilarIds()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        await registry.PublishAsync(await ana.CreateKeyAsync(), "acme.demo");
        var directory = Directory.CreateDirectory(Path.Combine(registry.Root, "archives")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(directory, "a.vpkg"), TestArchive.Create("acme-demo"));
        await RegistryCommands.ImportAsync(registry.Services, directory, "ana", TextWriter.Null);
        await registry.GetJsonAsync("api/v1/packages/acme-demo");
    }

    [Fact]
    public async Task ReservedPrefixesAlsoCoverOtherSeparators()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var admin = await registry.SignInAdminAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        var (anaKey, beaKey) = (await ana.CreateKeyAsync(), await bea.CreateKeyAsync());
        await registry.PublishAsync(beaKey, "acme-before");
        await Browser.SucceedAsync(admin.PostAsync("api/v1/admin/prefixes", new { prefix = "acme", owner = "ana" }));
        await Browser.SucceedAsync(admin.PostAsync("api/v1/admin/prefixes", new { prefix = "acme-labs", owner = "bea" }));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "conflict", await admin.PostAsync("api/v1/admin/prefixes", new { prefix = "acme.labs", owner = "ana" }));

        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "prefix_reserved", await registry.PushAsync(TestArchive.Create("acme-new"), beaKey));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "prefix_reserved", await registry.PushAsync(TestArchive.Create("acme_new.x"), beaKey));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "prefix_reserved", await registry.PushAsync(TestArchive.Create("acme_labs"), anaKey));
        await registry.PublishAsync(anaKey, "acme-new");
        await registry.PublishAsync(beaKey, "acme-labs.x");
        await registry.PublishAsync(beaKey, "acme-before", "1.1.0");

        // An older package with a similar id does not take names from the owner of the prefix.
        await registry.PublishAsync(anaKey, "acme.before");
    }

    [Fact]
    public async Task ReservedPrefixesProtectNewIdsAndMarkVerifiedPackages()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var admin = await registry.SignInAdminAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        var (anaKey, beaKey) = (await ana.CreateKeyAsync(), await bea.CreateKeyAsync());
        await registry.PublishAsync(beaKey, "acme.before");
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "forbidden", await ana.PostAsync("api/v1/admin/prefixes", new { prefix = "acme", owner = "ana" }));
        var reserved = await admin.PostJsonAsync("api/v1/admin/prefixes", new { prefix = "Acme.*", owner = "ana" });
        Assert.Equal("acme", reserved.GetProperty("prefix").GetString());
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "conflict", await admin.PostAsync("api/v1/admin/prefixes", new { prefix = "acme", owner = "bea" }));
        await Browser.SucceedAsync(admin.PostAsync("api/v1/admin/prefixes", new { prefix = "acme.tools", owner = "bea" }));

        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "prefix_reserved", await registry.PushAsync(TestArchive.Create("acme.new"), beaKey));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "prefix_reserved", await registry.PushAsync(TestArchive.Create("acme"), beaKey));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "prefix_reserved", await registry.PushAsync(TestArchive.Create("acme.tools.x"), anaKey));
        await registry.PublishAsync(anaKey, "acme.new");
        await registry.PublishAsync(beaKey, "acme.tools.x");
        await registry.PublishAsync(beaKey, "acme.before", "1.1.0");
        await registry.PublishAsync(beaKey, "acmeish.fine");
        Assert.Equal(
            [("acme.before", false), ("acme.new", true), ("acme.tools.x", true), ("acmeish.fine", false)],
            (await registry.GetJsonAsync("api/v1/packages?q=id:acme")).GetProperty("items").EnumerateArray()
                .Select(static item => (item.GetProperty("id").GetString()!, item.GetProperty("verified").GetBoolean())).Order());

        await Browser.SucceedAsync(admin.DeleteAsync("api/v1/admin/prefixes/acme"));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.NotFound, "not_found", await admin.DeleteAsync("api/v1/admin/prefixes/acme"));
        Assert.False((await registry.GetJsonAsync("api/v1/packages/acme.new")).GetProperty("verified").GetBoolean());
        Assert.Equal("acme.tools", Assert.Single((await admin.GetJsonAsync("api/v1/admin/prefixes")).EnumerateArray()).GetProperty("prefix").GetString());
    }

    [Fact]
    public async Task ReportsReachAdministratorsWhoCanUnlist()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var admin = await registry.SignInAdminAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        await registry.PublishAsync(await ana.CreateKeyAsync(), "acme.demo");
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.BadRequest, "invalid_request", await bea.PostAsync("api/v1/packages/acme.demo/report", new { reason = "malware", message = " " }));
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.BadRequest, "invalid_request", await bea.PostAsync("api/v1/packages/acme.demo/report", new { reason = "noise", message = "x" }));
        await Browser.SucceedAsync(bea.PostAsync("api/v1/packages/acme.demo/report", new { reason = "malware", message = "It is not a demo." }));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "forbidden", await bea.GetAsync("api/v1/admin/reports"));
        var report = Assert.Single((await admin.GetJsonAsync("api/v1/admin/reports")).GetProperty("items").EnumerateArray());
        Assert.Equal("bea", report.GetProperty("reportedBy").GetString());
        await Browser.SucceedAsync(admin.PutAsync("api/v1/packages/acme.demo/1.0.0/listing", new { listed = false }));
        Assert.True((await registry.VerifiedTargetsAsync())[TestArchive.Target("acme.demo", "1.0.0")].IsUnlisted);
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "not_owner", await registry.PushAsync(TestArchive.Create(version: "1.1.0"), await admin.CreateKeyAsync()));
    }

    [Fact]
    public async Task ReportsHaveALimitAndAnAge()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var admin = await registry.SignInAdminAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        var key = await ana.CreateKeyAsync();
        await registry.PublishAsync(key, "acme.demo");
        await registry.PublishAsync(key, "acme.other");

        // Another report of the same account about the same package takes the place of the first.
        await Browser.SucceedAsync(ReportAsync(bea, "acme.demo", "The first."));
        await Browser.SucceedAsync(ReportAsync(bea, "acme.demo", "The second."));
        await Browser.SucceedAsync(ReportAsync(ana, "acme.demo", "Mine."));
        Assert.Equal(["Mine.", "The second."], await MessagesAsync());

        await registry.Services.GetRequiredService<RegistryDatabase>().WriteAsync(
            session => FillReports(session, "bea", PackageManager.MaxReportsPerAccount - 1, registry.Clock.GetUtcNow()));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "conflict", await ReportAsync(bea, "acme.other", "One more."));
        await Browser.SucceedAsync(ReportAsync(bea, "acme.demo", "The third."));
        await Browser.SucceedAsync(ReportAsync(ana, "acme.other", "Also mine."));

        // The server removes the old ones when it starts and each hour, together with the sessions that ended.
        registry.Clock.Advance(TimeSpan.FromDays(179));
        await registry.StopAsync();
        await registry.StartAsync();
        await PublicationTests.WaitUntilAsync(() => Count("sessions") == 0);
        Assert.Equal(3, Count("reports"));
        registry.Clock.Advance(TimeSpan.FromDays(2));
        await registry.StopAsync();
        await registry.StartAsync();
        await PublicationTests.WaitUntilAsync(() => Count("reports") == 0);

        static Task<HttpResponseMessage> ReportAsync(Browser browser, string package, string message) =>
            browser.PostAsync($"api/v1/packages/{package}/report", new { reason = "malware", message });

        async Task<IEnumerable<string?>> MessagesAsync() => (await admin.GetJsonAsync("api/v1/admin/reports")).GetProperty("items").EnumerateArray()
            .Select(static report => report.GetProperty("message").GetString()).Order();

        long Count(string table) => registry.Services.GetRequiredService<RegistryDatabase>().Read(session => session.Number("SELECT count(*) FROM " + table));
    }

    [Fact]
    public async Task ManyReportsOfOneAccountDoNotCloseTheDoorToTheOthers()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        using var cleo = await registry.SignUpAsync("cleo");
        using var dan = await registry.SignUpAsync("dan");
        var key = await ana.CreateKeyAsync();
        await registry.PublishAsync(key, "acme.demo");
        await registry.PublishAsync(key, "acme.other");
        var database = registry.Services.GetRequiredService<RegistryDatabase>();
        await Browser.SucceedAsync(ReportAsync(ana, "acme.demo"));
        await database.WriteAsync(session =>
        {
            FillReports(session, "bea", 3, registry.Clock.GetUtcNow());
            FillReports(session, "dan", PackageManager.MaxReports - 4, registry.Clock.GetUtcNow());
        });
        var oldest = Oldest("dan");

        // The account with the most reports loses its oldest one.
        await Browser.SucceedAsync(ReportAsync(cleo, "acme.demo"));
        Assert.Equal((1, 3, 1, PackageManager.MaxReports - 5), Counts());
        Assert.Equal(oldest + 1, Oldest("dan"));

        // The registry is full again, with one report of each of many accounts instead of all the ones of Dan.
        await database.WriteAsync(session =>
        {
            session.Execute("DELETE FROM reports WHERE user_id = (SELECT id FROM users WHERE handle = 'dan')");
            session.Execute(
                """
                WITH RECURSIVE counter(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM counter WHERE n < $count)
                INSERT INTO users(handle, email, password_hash, created_at) SELECT 'many-' || n, 'many-' || n, '', $now FROM counter
                """,
                ("$count", PackageManager.MaxReports - 5), ("$now", registry.Clock.GetUtcNow()));
            session.Execute(
                """
                INSERT INTO reports(package_id, user_id, reason, message, created_at)
                SELECT (SELECT id FROM packages WHERE name = 'acme.demo'), id, 'other', 'filler', $now FROM users WHERE handle LIKE 'many-%'
                """,
                ("$now", registry.Clock.GetUtcNow()));
        });

        // Bea has three, so another account can have two. After that a new one would only take the place of another.
        await Browser.SucceedAsync(ReportAsync(cleo, "acme.other"));
        Assert.Equal((1, 2, 2, 0), Counts());
        await RegistryFixture.AssertProblemAsync((HttpStatusCode)507, "registry_full", await ReportAsync(ana, "acme.other"));
        Assert.Equal((1, 2, 2, 0), Counts());
        await Browser.SucceedAsync(ReportAsync(dan, "acme.other"));
        Assert.Equal(1, CountOf("dan"));
        await Browser.SucceedAsync(ReportAsync(ana, "acme.demo"));
        Assert.Contains(registry.Log, static line => line.StartsWith("Warning: refused code=registry_full account=ana ", StringComparison.Ordinal));

        static Task<HttpResponseMessage> ReportAsync(Browser browser, string package) =>
            browser.PostAsync($"api/v1/packages/{package}/report", new { reason = "malware", message = "It steals passwords." });

        long Oldest(string handle) => database.Read(session => session.Number(
            "SELECT min(r.id) FROM reports r JOIN users u ON u.id = r.user_id WHERE u.handle = $handle", ("$handle", handle)));

        (long, long, long, long) Counts() => (CountOf("ana"), CountOf("bea"), CountOf("cleo"), CountOf("dan"));

        long CountOf(string handle) => database.Read(session => session.Number(
            "SELECT count(*) FROM reports r JOIN users u ON u.id = r.user_id WHERE u.handle = $handle", ("$handle", handle)));
    }

    private static int FillReports(RegistrySession session, string handle, long count, DateTimeOffset now) => session.Execute(
        """
        WITH RECURSIVE counter(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM counter WHERE n < $count)
        INSERT INTO reports(package_id, user_id, reason, message, created_at)
        SELECT (SELECT id FROM packages WHERE name = 'acme.demo'), (SELECT id FROM users WHERE handle = $handle), 'other', 'filler', $now FROM counter
        """,
        ("$count", count), ("$handle", handle), ("$now", now));

    private static Task<HttpResponseMessage> SetListedAsync(RegistryFixture registry, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "api/v1/packages/acme.demo/1.0.0/listing") { Content = System.Net.Http.Json.JsonContent.Create(new { listed = false }) };
        request.Headers.Add("X-Vela-ApiKey", key);
        return registry.Client.SendAsync(request);
    }
}
