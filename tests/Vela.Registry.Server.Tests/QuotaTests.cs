using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Vela.Registry.Server.Tests;

public sealed class QuotaTests
{
    [Fact]
    public async Task AnAccountHasDailyLimitsThatResetAtMidnight()
    {
        await using var registry = await RegistryFixture.CreateAsync(("MaxVersionsPerDay", "3"), ("MaxNewPackagesPerDay", "2"));
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        var (key, other) = (await ana.CreateKeyAsync(), await bea.CreateKeyAsync());
        await registry.PublishAsync(key, "acme.a");
        await registry.PublishAsync(key, "acme.b");
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.TooManyRequests, "daily_quota_exceeded", await registry.PushAsync(TestArchive.Create("acme.c"), key));
        await registry.PublishAsync(key, "acme.a", "1.1.0");
        using (var refused = await registry.PushAsync(TestArchive.Create("acme.a", "1.2.0"), key))
        {
            // The answer says which limit, how much of it is used and when it starts again.
            var text = await refused.Content.ReadAsStringAsync();
            Assert.Contains("published 3 versions today and may publish 3", text, StringComparison.Ordinal);
            Assert.Contains("00:00 UTC", text, StringComparison.Ordinal);
            Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromDays(1));
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.TooManyRequests, "daily_quota_exceeded", refused);
        }

        // Nothing of a refused version is left, and other accounts are not affected.
        Assert.Equal(3, (await registry.VerifiedTargetsAsync()).Count);
        Assert.Empty(Directory.GetFileSystemEntries(registry.UploadsPath));
        await registry.PublishAsync(other, "bea.a");
        registry.Clock.Advance(TimeSpan.FromDays(1));
        await registry.PublishAsync(key, "acme.c");
    }

    [Fact]
    public async Task BytesAreLimitedPerDayAndInTotalAndAnAdministratorCanRaiseThem()
    {
        var readme = new string('a', 60_000);
        var archive = TestArchive.Create("acme.a", "1.0.0", "readme = \"README.md\"", files: ("README.md", Encoding.UTF8.GetBytes(readme)));
        Assert.True(archive.Length < 5_000);
        await using var registry = await RegistryFixture.CreateAsync(("MaxBytesPerDay", "100000"), ("MaxAccountBytes", "150000"));
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();

        // A small archive counts with the text that the database keeps of it.
        await Browser.SucceedAsync(registry.PushAsync(archive, key));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.TooManyRequests, "daily_quota_exceeded", await PushAsync("1.1.0"));
        registry.Clock.Advance(TimeSpan.FromDays(1));
        await Browser.SucceedAsync(PushAsync("1.1.0"));
        registry.Clock.Advance(TimeSpan.FromDays(1));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "storage_quota_exceeded", await PushAsync("1.2.0"));

        Assert.Contains("150000", await registry.CommandAsync("set-limits", "ANA"), StringComparison.Ordinal);
        Assert.Contains("1000000", await registry.CommandAsync("set-limits", "ana", "--total-bytes", "1000000", "--versions-per-day", "1"), StringComparison.Ordinal);
        await Browser.SucceedAsync(PushAsync("1.2.0"));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.TooManyRequests, "daily_quota_exceeded", await registry.PushAsync(TestArchive.Create("acme.b"), key));
        Assert.Contains("150000", await registry.CommandAsync("set-limits", "ana", "--defaults"), StringComparison.Ordinal);
        Assert.Equal(2, (await registry.CommandAsync("audit")).Split("set-limits").Length - 1);

        Task<HttpResponseMessage> PushAsync(string version) => registry.PushAsync(
            TestArchive.Create("acme.a", version, "readme = \"README.md\"", files: ("README.md", Encoding.UTF8.GetBytes(readme))), key);
    }

    [Fact]
    public async Task ParallelUploadsCannotPassALimitTogether()
    {
        await using var registry = await RegistryFixture.CreateAsync(("MaxVersionsPerDay", "2"), ("MaxConcurrentUploads", "8"), ("MaxUploadsPerClient", "8"));
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => registry.PushAsync(TestArchive.Create("acme.p" + index), key)));
        Assert.Equal(2, answers.Count(static answer => answer.StatusCode == HttpStatusCode.Created));
        Assert.Equal(6, answers.Count(static answer => answer.StatusCode == HttpStatusCode.TooManyRequests));
        Assert.Equal(2, (await registry.VerifiedTargetsAsync()).Count);
    }

    [Theory]
    [InlineData("MaxTotalBytes", "2500")]
    [InlineData("MaxSignedListBytes", "900")]
    public async Task AFullRegistryAcceptsNoVersionButStillUnlists(string setting, string value)
    {
        await using var registry = await RegistryFixture.CreateAsync((setting, value));
        var published = 0;
        foreach (var owner in new[] { "ana", "bea", "cleo", "dora", "eva" })
        {
            using var browser = await registry.SignUpAsync(owner);
            using var answer = await registry.PushAsync(TestArchive.Create(owner + ".demo"), await browser.CreateKeyAsync());
            if (answer.StatusCode != HttpStatusCode.Created)
            {
                await RegistryFixture.AssertProblemAsync(HttpStatusCode.InsufficientStorage, "registry_full", answer);
                break;
            }

            published++;
            await Browser.SucceedAsync(browser.PutAsync($"api/v1/packages/{owner}.demo/1.0.0/listing", new { listed = false }));
        }

        Assert.InRange(published, 1, 4);
        Assert.Equal(published, (await registry.VerifiedTargetsAsync()).Count(static target => target.Value.IsUnlisted));
    }

    [Fact]
    public async Task AnImportIgnoresTheLimitsOfAccountsButNotTheOneOfTheRegistry()
    {
        await using var registry = await RegistryFixture.CreateAsync(("MaxVersionsPerDay", "1"), ("MaxAccountBytes", "1000"), ("MaxTotalBytes", "4000"));
        using var admin = await registry.SignInAdminAsync();
        var directory = Directory.CreateDirectory(Path.Combine(registry.Root, "archives")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(directory, "a.vpkg"), TestArchive.Create("acme.a"));
        await File.WriteAllBytesAsync(Path.Combine(directory, "b.vpkg"), TestArchive.Create("acme.b"));
        var output = new StringWriter();
        await RegistryCommands.ImportAsync(registry.Services, directory, null, output);
        Assert.Contains("2 of 2", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("set-limits", output.ToString(), StringComparison.Ordinal);
        foreach (var index in Enumerable.Range(0, 8))
        {
            await File.WriteAllBytesAsync(Path.Combine(directory, $"c{index}.vpkg"), TestArchive.Create("acme.c" + index));
        }

        var full = await Assert.ThrowsAsync<RegistryProblem>(() => RegistryCommands.ImportAsync(registry.Services, directory, null, output));
        Assert.Equal("registry_full", full.Code);
        Assert.Equal(2, (await registry.VerifiedTargetsAsync()).Count);
    }

    [Fact]
    public async Task AnOlderDatabaseGetsItsCountersAndLosesStaleInvitations()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        await registry.StopAsync();
        SqliteConnection.ClearAllPools();
        File.Delete(Path.Combine(registry.DataPath, RegistrySettings.DatabaseFile));
        using (var old = new RegistrySession(new SqliteConnection($"Data Source={Path.Combine(registry.DataPath, RegistrySettings.DatabaseFile)};Pooling=False")))
        {
            old.Connection.Open();
            RegistrySchema.Migrate(old, 1);
            old.Execute(
                """
                INSERT INTO users(id, handle, email, password_hash, created_at) VALUES(1, 'ana', 'a', '', 0), (2, 'bea', 'b', '', 0), (3, 'cleo', 'c', '', 0);
                INSERT INTO packages(id, name, created_at, updated_at) VALUES(1, 'acme-a', 0, 0);
                INSERT INTO prefixes VALUES('acme_b', 1);
                INSERT INTO owners VALUES(1, 1);
                INSERT INTO invitations VALUES(1, 3, 1, 0), (1, 2, 3, 0);
                INSERT INTO versions(id, package_id, version, prerelease, kind, authors, tags, targets, has_icon, size, sha256, published_at, published_by)
                VALUES(1, 1, '1.0.0', 0, 'library', '', '', '', 0, 1000, 'aa', 0, 1), (2, 1, '1.1.0', 0, 'library', '', '', '', 0, 500, 'bb', 0, 1);
                INSERT INTO readmes VALUES(2, 'ñandú');
                INSERT INTO tuf_targets VALUES(1, 2000000000, 0, 'key', x'00');
                """);
        }

        await registry.StartAsync();
        var database = registry.Services.GetRequiredService<RegistryDatabase>();
        Assert.Equal(1507, database.Read(static session => session.Number("SELECT total_bytes FROM usage WHERE user_id = 1")));
        Assert.Equal(1507, database.Read(static session => session.Number("SELECT total_bytes FROM usage WHERE user_id = 0")));
        Assert.Equal(3, database.Read(static session => session.Number("SELECT user_id FROM invitations")));
        Assert.Equal(("acme.a", "acme.b"), database.Read(static session => session.First(
            "SELECT p.folded, x.folded FROM packages p, prefixes x", static row => (row.GetString(0), row.GetString(1)))));

        // The metadata version continues from the one that clients have seen.
        Assert.Equal(2, (await registry.VerifiedTargetsAsync()).Count);
        Assert.Equal(2_000_000_001, registry.Services.GetRequiredService<TargetsPublisher>().Current().Version);
    }
}
