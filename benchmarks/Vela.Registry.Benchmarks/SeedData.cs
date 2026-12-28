using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vela.Registry.Server;

namespace Vela.Registry.Benchmarks;

/// <summary>Publishes invented packages through the server's own validation, signing and storage.</summary>
internal static class SeedData
{
    public const string Password = "vela-demo-2026";

    private static readonly string[] Owners = ["demo-admin", "acme", "northwind", "contoso-labs", "ada-tools"];
    private static readonly string[] Prefixes = ["acme", "northwind", "contoso", "ada"];
    private static readonly string[] Areas = ["http", "json", "math", "text", "time", "csv", "auth", "cache", "queue", "sql", "files", "colors", "geo", "log", "retry", "crypto", "graph", "money", "yaml", "metrics"];
    private static readonly string[] Roles = ["client", "core", "tools", "server", "testing", "adapters", "extras", "formats", "streams", "rules"];
    private static readonly string[] Licenses = ["MIT", "Apache-2.0", "BSD-3-Clause", "MPL-2.0"];
    private static readonly string[] Platforms = ["windows", "linux", "macos", "wasm"];

    public static async Task<int> RunAsync(int count)
    {
        var settings = RegistrySettings.FromConfiguration(new ConfigurationBuilder().AddEnvironmentVariables().Build());
        var services = new ServiceCollection();
        services.AddLogging();
        RegistryApplication.AddServices(services, settings);
        await using var provider = services.BuildServiceProvider();
        var accounts = provider.GetRequiredService<AccountService>();
        var database = provider.GetRequiredService<RegistryDatabase>();
        foreach (var owner in Owners)
        {
            if (!database.Read(session => session.Exists("SELECT 1 FROM users WHERE handle = $handle", ("$handle", owner))))
            {
                await accounts.CreateAsync(owner, owner + "@example.test", Password, isAdmin: owner == Owners[0], CancellationToken.None);
            }
        }

        var work = Directory.CreateTempSubdirectory("vela-seed-").FullName;
        try
        {
            // The same seed always creates the same packages.
            var random = new Random(20261222);
            for (var index = 0; index < Prefixes.Length; index++)
            {
                var directory = Directory.CreateDirectory(Path.Combine(work, Owners[index + 1])).FullName;
                for (var package = index; package < count; package += Prefixes.Length)
                {
                    WritePackage(directory, Name(package), package, random);
                }

                await RegistryCommands.ImportAsync(provider, directory, Owners[index + 1], Console.Out);
            }
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }

        var administrator = new Caller(UserId: 0, Owners[0], IsAdmin: true, Key: null);
        await provider.GetRequiredService<PackageManager>().ReservePrefixAsync(administrator, new PrefixEntry("acme", "acme"), CancellationToken.None);
        await AddHistoryAsync(database);
        Console.WriteLine($"Accounts: {string.Join(", ", Owners)}. Password of each: {Password}");
        return 0;
    }

    public static string Name(int index)
    {
        var (prefix, rest) = (Prefixes[index % Prefixes.Length], index / Prefixes.Length);
        var name = $"{prefix}.{Areas[rest % Areas.Length]}";
        rest /= Areas.Length;
        if (rest == 0)
        {
            return name;
        }

        name += "." + Roles[(rest - 1) % Roles.Length];
        rest = (rest - 1) / Roles.Length;
        return rest == 0 ? name : name + rest.ToString(CultureInfo.InvariantCulture);
    }

    private static void WritePackage(string directory, string name, int index, Random random)
    {
        var parts = name.Split('.');
        string[] versions = (index % 6) switch
        {
            0 => ["1.0.0", "1.1.0", "1.2.0", "2.0.0-beta.1"],
            1 => ["0.1.0", "0.2.0"],
            2 => ["1.0.0-rc.1"],
            3 => ["1.0.0", "2.0.0", "2.0.1"],
            _ => ["1.0.0"]
        };
        var dependency = index >= Prefixes.Length * 2 ? Name(random.Next(index / 2)) : null;
        foreach (var version in versions)
        {
            var toml = new StringBuilder()
                .Append(CultureInfo.InvariantCulture, $"[package]\nname = \"{name}\"\nversion = \"{version}\"\nkind = \"{(index % 11 == 7 ? "application" : "source-library")}\"\n")
                .Append(CultureInfo.InvariantCulture, $"title = \"{string.Join(' ', parts.Select(static part => char.ToUpperInvariant(part[0]) + part[1..]))}\"\n")
                .Append(CultureInfo.InvariantCulture, $"summary = \"Small {parts[1]} {(parts.Length > 2 ? parts[2] : "library")} for Vela programs.\"\n")
                .Append(CultureInfo.InvariantCulture, $"description = \"Demonstration data. {name} shows how a {parts[1]} package looks in the gallery; its code only returns a number.\"\n")
                .Append(CultureInfo.InvariantCulture, $"authors = \"{parts[0]} team\"\nlicense = \"{Licenses[index % Licenses.Length]}\"\ntags = \"{string.Join(", ", parts[1..])}, demo\"\n")
                .Append(CultureInfo.InvariantCulture, $"project_url = \"https://example.test/{name}\"\nrepository_url = \"https://example.test/git/{name}\"\nrelease_notes = \"Version {version} of the demonstration data.\"\n");
            if (index % 3 == 0)
            {
                toml.Append(CultureInfo.InvariantCulture, $"targets = \"{string.Join(", ", Platforms.Take(1 + (index % 4)))}\"\n");
            }

            var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
            {
                [index % 11 == 7 ? "src/main.vela" : "src/lib.vela"] = Encoding.UTF8.GetBytes(index % 11 == 7
                    ? "fn main() -> Int { return 0; }\n"
                    : $"fn {parts[^1]}_value() -> Int {{ return {index}; }}\n"),
                ["README.md"] = Encoding.UTF8.GetBytes(
                    $"# {name}\n\nDemonstration package for the gallery.\n\n## Install\n\n```\nvela package add {name}@{version}\n```\n\n## Use\n\n```vela\ninclude {name} as demo;\n```\n\n| Function | Result |\n| --- | --- |\n| `{parts[^1]}_value` | {index} |\n")
            };
            if (index % 4 != 3)
            {
                toml.Append("icon = \"icon.png\"\n");
                files["icon.png"] = CreateIcon(index);
            }

            if (dependency is not null && index % 3 != 1)
            {
                toml.Append(CultureInfo.InvariantCulture, $"\n[dependencies]\n{dependency} = \">=0.1.0\"\n");
            }

            files["vela.toml"] = Encoding.UTF8.GetBytes(toml.ToString());
            WriteArchive(Path.Combine(directory, $"{name}.{version}.vpkg"), name, version, files);
        }
    }

    private static void WriteArchive(string path, string name, string version, SortedDictionary<string, byte[]> files)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, content) in files)
        {
            using var stream = archive.CreateEntry(entry).Open();
            stream.Write(content);
        }

        using var list = archive.CreateEntry("vpkg.json").Open();
        JsonSerializer.Serialize(list, new
        {
            formatVersion = 1,
            name,
            version,
            kind = "source-library",
            files = files.Select(static file => new { path = file.Key, sha256 = Convert.ToHexStringLower(SHA256.HashData(file.Value)) })
        });
    }

    /// <summary>Spreads publication dates over two years and invents a plausible download history.</summary>
    private static Task AddHistoryAsync(RegistryDatabase database) => database.WriteAsync(session =>
    {
        var random = new Random(7);
        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime).DayNumber;
        var packages = session.All("SELECT id FROM packages ORDER BY id", static row => row.GetInt64(0));
        foreach (var package in packages)
        {
            var age = random.Next(40, 700);
            var versions = session.All("SELECT id FROM versions WHERE package_id = $id ORDER BY id", static row => row.GetInt64(0), ("$id", package));
            session.Execute("UPDATE packages SET created_at = $at WHERE id = $id", ("$at", now.AddDays(-age)), ("$id", package));
            // Few packages are popular and most are not.
            var popularity = Math.Pow(random.NextDouble(), 6) * 400;
            for (var index = 0; index < versions.Count; index++)
            {
                var published = now.AddDays(-age + (age * index / versions.Count)).AddMinutes(-random.Next(1440));
                session.Execute("UPDATE versions SET published_at = $at WHERE id = $id", ("$at", published), ("$id", versions[index]));
                session.Execute("UPDATE packages SET updated_at = $at WHERE id = $id", ("$at", published), ("$id", package));
                long total = 0;
                for (var day = 60; day >= 0; day -= packages.Count > 500 ? 10 : 1)
                {
                    var count = (long)(popularity * random.NextDouble() / (versions.Count - index)) + (random.Next(4) == 0 ? 1 : 0);
                    if (count > 0 && now.AddDays(-day) > published)
                    {
                        session.Execute(
                            "INSERT INTO downloads_daily(version_id, day, count) VALUES($id, $day, $count) ON CONFLICT DO NOTHING",
                            ("$id", versions[index]), ("$day", (long)today - day), ("$count", count));
                        session.Execute(
                            "INSERT INTO downloads_hourly(hour, count) VALUES($hour, $count) ON CONFLICT DO UPDATE SET count = count + $count",
                            ("$hour", (now.AddDays(-day).ToUnixTimeSeconds() / 3600) - random.Next(24)), ("$count", count));
                        total += count;
                    }
                }

                session.Execute("UPDATE versions SET downloads = $total WHERE id = $id", ("$total", total), ("$id", versions[index]));
            }

            session.Execute("UPDATE packages SET downloads = (SELECT sum(downloads) FROM versions WHERE package_id = $id) WHERE id = $id", ("$id", package));
        }

        session.Execute(
            """
            UPDATE versions SET deprecation_reason = 'legacy', deprecation_message = 'Demonstration of a deprecated version.'
            WHERE version = '0.1.0'
            """);
    });

    /// <summary>Encodes a 64 by 64 two-colour PNG, different for each package.</summary>
    private static byte[] CreateIcon(int index)
    {
        const int Size = 64;
        var (red, green, blue) = ((byte)(40 + (index * 67 % 180)), (byte)(40 + (index * 113 % 180)), (byte)(60 + (index * 41 % 180)));
        var pixels = new byte[Size * ((Size * 3) + 1)];
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var light = (((x / 16) + (index % 5)) ^ (y / 16)) % 3 == 0;
                var pixel = pixels.AsSpan((y * ((Size * 3) + 1)) + 1 + (x * 3), 3);
                (pixel[0], pixel[1], pixel[2]) = light ? ((byte)245, (byte)245, (byte)250) : (red, green, blue);
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(pixels);
        }

        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, Size);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], Size);
        (header[8], header[9]) = (8, 2);
        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(png, "IHDR"u8, header);
        WriteChunk(png, "IDAT"u8, compressed.ToArray());
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void WriteChunk(MemoryStream png, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        png.Write(type);
        png.Write(data);
        var crc = 0xFFFF_FFFF;
        foreach (var part in (ReadOnlySpan<byte>)[.. type, .. data])
        {
            crc ^= part;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ (0xEDB8_8320 & (0 - (crc & 1)));
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
        png.Write(number);
    }
}
