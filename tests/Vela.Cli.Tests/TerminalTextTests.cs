using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Vela.Cli.Tests;

/// <summary>The terminal shows the text of a project and does not obey it.</summary>
public sealed partial class TerminalTextTests : IDisposable
{
    /// <summary>Changes the title, clears the screen, reverses the text and does the first one with the pictures of the code page 437.</summary>
    private const string Commands = "\e]0;a\a\u009b2J\u202eb\u2066\u2190]0;c\u2022";

    private readonly string _root = Directory.CreateTempSubdirectory("vela-terminal-").FullName;

    [Theory]
    [InlineData("never")]
    [InlineData("always")]
    public async Task ALineOfASourceIsText(string color)
    {
        // Windows does not accept the first 32 characters in the name of a file.
        var name = OperatingSystem.IsWindows() ? "n\u202eb.vela" : $"n{Commands}\nerror b.vela";
        await File.WriteAllTextAsync(Path.Combine(_root, name), $"fn main() -> Int {{\n    return \"{Commands}\"; // {Commands}\n}}\n");

        var lines = await RunAsync(1, "check", name, "--color", color);

        var source = Assert.Single(lines, static line => line.Contains("return ", StringComparison.Ordinal));
        Assert.Matches("\"[\u241b?]\\]0;a[\u2407?]", source);
        var mark = Assert.Single(lines, static line => line.Contains('^'));
        Assert.Equal(source.LastIndexOf('"') - source.IndexOf('"'), mark.LastIndexOf('~') - mark.IndexOf('^'));
    }

    [Theory]
    [InlineData("never")]
    [InlineData("always")]
    public async Task AValueOfAManifestIsText(string color)
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        await File.WriteAllTextAsync(Path.Combine(_root, "src", "main.vela"), "fn main() { }\n");
        await File.WriteAllTextAsync(Path.Combine(_root, "vela.toml"), $"[package]\nname = \"{Commands}\"\nversion = \"1.0.0\"\nkind = \"application\"\n");

        var lines = await RunAsync(2, "check", ".", "--color", color);

        Assert.Matches("package name '[\u241b?]\\]0;a[\u2407?].* is invalid", Assert.Single(lines, static line => line.StartsWith("error ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task TheLinesOfAnErrorDoNotLookLikeOtherMessages()
    {
        var lines = await RunAsync(2, "check", "missing\nerror X: \r\nerror Y.vela");

        Assert.Single(lines, static line => line.StartsWith("error ", StringComparison.Ordinal));
        Assert.Contains("  error X: ", lines);
    }

    [Theory]
    [InlineData("Año 2026\t[x] 'ñ' 日本 → 😀", "Año 2026\t[x] 'ñ' 日本 → 😀")]
    [InlineData("\0\e\u001f\r\n\u007f", "\u2400\u241b\u241f\u240d\u240a\u2421")]
    [InlineData("\u0080\u0085\u009f\u00a0", "\ufffd\ufffd\ufffd\u00a0")]
    [InlineData("\u2027\u2028\u2029\u202a\u202e\u202f", "\u2027\ufffd\ufffd\ufffd\ufffd\u202f")]
    [InlineData("\u2065\u2066\u2069\u206a", "\u2065\ufffd\ufffd\u206a")]
    [InlineData("\u061b\u061c\u061d\u200d\u200e\u200f\u2010", "\u061b\ufffd\u061d\u200d\ufffd\ufffd\u2010")]
    public void PlainChangesOnlyWhatATerminalObeys(string text, string expected) =>
        Assert.Equal(expected, TerminalText.Plain(text, null));

    [Theory]
    [InlineData(437)]
    [InlineData(850)]
    [InlineData(1252)]
    [InlineData(932)]
    public void NoCharacterIsAControlByteInACodePage(int number)
    {
        var codePage = CodePagesEncodingProvider.Instance.GetEncoding(number)!;
        for (var code = 0; code <= char.MaxValue; code++)
        {
            var bytes = codePage.GetBytes(TerminalText.Plain(((char)code).ToString(), codePage));
            Assert.True(code == '\t' || !bytes.Any(static value => value is < 0x20 or 0x7f), $"U+{code:X4} is {Convert.ToHexString(bytes)}");
        }
    }

    /// <summary>Runs the compiler and returns its lines without the colors, after checking that they have no control characters.</summary>
    private async Task<string[]> RunAsync(int expected, params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "vela.exe" : "vela"), arguments)
        {
            WorkingDirectory = _root,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["VELA_HOME"] = Path.Combine(_root, "home");
        start.Environment["VELA_CACHE_DIR"] = Path.Combine(_root, "cache");
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = Colors().Replace(await process.StandardOutput.ReadToEndAsync() + await error, string.Empty);
        await process.WaitForExitAsync();

        Assert.True(process.ExitCode == expected, output);
        Assert.DoesNotContain(output, static character => (char.IsControl(character) && character is not ('\r' or '\n' or '\t'))
            || character is (>= '\u2028' and <= '\u202e') or (>= '\u2066' and <= '\u2069'));
        return output.Split(["\r\n", "\n"], StringSplitOptions.None);
    }

    [GeneratedRegex("\e\\[[0-9;]*m")]
    private static partial Regex Colors();

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
