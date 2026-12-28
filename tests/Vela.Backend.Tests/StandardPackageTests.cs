using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>What the published packages of <c>packages/vela.std.*</c> do with text that somebody else wrote.</summary>
[Collection(GeneratedBuildGroup.Name)]
public sealed class StandardPackageTests
{
    [Fact]
    public async Task AMessageCannotAddALineToTheLogOrChangeTheTerminal()
    {
        var lines = await RunAsync("vela.std.log", """
            include vela.std.log as log;
            include vela.core.text as text;

            fn main() -> Void {
                let logger = log.logger("worker", color: false);
                logger.info("\"ñandú\" \\ 10%\ttab");
                for code in 0..160 {
                    if (code < 32 && code != 9) || code > 126 {
                        logger.info(text.from_code_point(code));
                    }
                }
                logger.info("one\ntwo");
                log.logger("a\nb", color: false).info("");
                let emoji = text.from_code_point(128512);
                logger.info("cut\n" + text.slice(emoji, 0, 1));
            }
            """);

        string[] escaped = [.. Enumerable.Range(0, 32).Where(static code => code != '\t').Concat(Enumerable.Range(127, 33))
            .Select(static code => $"[info] worker: \"{(char)code switch { '\b' => @"\b", '\n' => @"\n", '\f' => @"\f", '\r' => @"\r", _ => $@"\u{code:X4}" }}\"")];
        Assert.Equal(
            ["[info] worker: \"ñandú\" \\ 10%\ttab", .. escaped, @"[info] worker: ""one\ntwo""", @"[info] ""a\nb"": ", "[info] worker: \"cut\\n\uFFFD\""], lines);
    }

    [Fact]
    public async Task AValueCannotAddALineToARequest()
    {
        // Nothing listens on port 1, so a request that is not refused fails with another exception.
        var lines = await RunAsync("vela.std.http", """
            include vela.std.http as http;
            include vela.concurrent as concurrent;

            async fn main() -> Void {
                let never = concurrent.create();
                try { print(await http.get("127.0.0.1", 1, "/a b", never)); } catch VelaAssertionException e { print("path 1"); }
                try { print(await http.get("127.0.0.1", 1, "/a\nX: 1", never)); } catch VelaAssertionException e { print("path 2"); }
                try { print(await http.get_with_headers("127.0.0.1", 1, "/a\rX: 1", "", never)); } catch VelaAssertionException e { print("path 3"); }
                try { print(await http.get("127.0.0.1\r\nX: 1", 1, "/", never)); } catch VelaAssertionException e { print("host"); }
                try { print(await http.post("127.0.0.1", 1, "/", "", "text/plain\r\nX: 1", never)); } catch VelaAssertionException e { print("type"); }
                try { print(await http.get("127.0.0.1", 1, "/a%20b", never)); } catch VelaNetworkException e { print("sent"); }
            }
            """);

        Assert.Equal(["path 1", "path 2", "path 3", "host", "type", "sent"], lines);
    }

    private static Task<string[]> RunAsync(string package, string program) =>
        LanguageFeatureTests.RunAsync(VelaCompiler.Compile(
        [
            new VelaSourceDocument(new SourceText(File.ReadAllText(PackageSource(package)), PackageSource(package)), package),
            new VelaSourceDocument(new SourceText(program, "standard-package.vela"))
        ]));

    private static string PackageSource(string package)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "packages", package, "src", "lib.vela");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("Unable to locate the Vela repository root.");
    }
}
