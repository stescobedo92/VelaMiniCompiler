using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Vela.Registry.Server.Tests;

public sealed class TargetsDocumentTests
{
    [Fact]
    public async Task ChangingADocumentGivesTheBytesOfSigningTheWholeList()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        var key = registry.Services.GetRequiredService<RegistryTrust>().TargetsKey;
        var random = new Random(7);
        var expected = new SortedDictionary<string, SignedTarget>(StringComparer.Ordinal);
        var document = TargetsDocument.Sign([], 1, DateTimeOffset.UnixEpoch, key);
        for (var version = 2; version < 400; version++)
        {
            // Names that contain each other and the words of the format, in changes of one to four entries.
            var changes = new Dictionary<string, TargetChange>(StringComparer.Ordinal);
            for (var count = random.Next(1, 5); count > 0; count--)
            {
                string[] names = ["a", "a.a", "a-a", "length", "hashes.length", "z", "custom", "a0"];
                var target = new SignedTarget(
                    names[random.Next(names.Length)], string.Create(CultureInfo.InvariantCulture, $"{random.Next(3)}.{random.Next(12)}.0"),
                    random.NextInt64(1, 1L << random.Next(1, 40)), Convert.ToHexStringLower(SHA256.HashData(BitConverter.GetBytes(random.Next()))), random.Next(3) != 0);
                var kind = !expected.ContainsKey(target.Path) ? TargetChangeKind.Add : version > 200 || random.Next(3) == 0 ? TargetChangeKind.Remove : TargetChangeKind.Update;
                changes[target.Path] = new TargetChange(kind, target);
            }

            foreach (var (path, change) in changes)
            {
                if (change.Kind == TargetChangeKind.Remove)
                {
                    expected.Remove(path);
                }
                else
                {
                    expected[path] = change.Target;
                }
            }

            document = document.With([.. changes.Values], version, DateTimeOffset.UnixEpoch.AddDays(version), key);
            var whole = TargetsDocument.Restore(expected.Values, version, document.Expires, key.Id, document.Signature);
            Assert.True(whole.Content.Span.SequenceEqual(document.Content.Span), $"different bytes at version {version}");
        }

        Assert.NotEmpty(expected);
    }

    [Fact]
    public async Task ACommandThatSignsMeanwhileDoesNotLoseAPublication()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        await registry.PublishAsync(key, "acme.first");
        await using var command = registry.CreateCommandServices();
        var manager = command.GetRequiredService<PackageManager>();
        var listing = Task.Run(async () =>
        {
            for (var index = 0; index < 41; index++)
            {
                await manager.SetListedAsync(new Caller(1, "ana", IsAdmin: false, Key: null), "acme.first", "1.0.0", new ListingRequest(index % 2 != 0), CancellationToken.None);
            }
        });
        for (var index = 0; index < 20; index++)
        {
            await registry.PublishAsync(key, "acme.p" + index);
            Assert.Contains(TestArchive.Target("acme.p" + index, "1.0.0"), (await registry.VerifiedTargetsAsync()).Keys);
        }

        await listing;
        var targets = await registry.VerifiedTargetsAsync();
        Assert.Equal(21, targets.Count);
        Assert.True(targets[TestArchive.Target("acme.first", "1.0.0")].IsUnlisted);
    }
}
