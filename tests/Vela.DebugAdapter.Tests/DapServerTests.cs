using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Vela.DebugAdapter.Tests;

/// <summary>Protocol and breakpoint-validation coverage for the debug adapter.</summary>
public sealed class DapServerTests
{
    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    [InlineData(9, false)]
    public void IsVerifiedBreakpointRequiresAnExecutableLine(int line, bool expected)
    {
        string[] lines = ["fn main() -> Int {", "", "    // comment", "    return 1;", "}"];

        var verified = DapServer.IsVerifiedBreakpoint(lines, line, out var message);

        Assert.Equal(expected, verified);
        Assert.Equal(expected, message is null);
    }

    [Theory]
    [InlineData(@"C:\code\app.vela:12:5", @"C:\code\app.vela", 12, 5)]
    [InlineData("/home/dev/app.vela:3:9", "/home/dev/app.vela", 3, 9)]
    public void TryParseLocationSplitsPathLineAndColumn(string location, string path, int line, int column)
    {
        Assert.True(DapServer.TryParseLocation(location, out var parsedPath, out var parsedLine, out var parsedColumn));
        Assert.Equal(path, parsedPath);
        Assert.Equal(line, parsedLine);
        Assert.Equal(column, parsedColumn);
    }

    [Theory]
    [InlineData("{\"type\":\"hello\",\"token\":\"abc123\"}", true)]
    [InlineData("{\"type\":\"hello\",\"token\":\"wrong\"}", false)]
    [InlineData("{\"type\":\"hello\",\"pid\":1}", false)]
    [InlineData("{\"type\":\"stopped\",\"token\":\"abc123\"}", false)]
    [InlineData("not json", false)]
    public void IsValidHelloRequiresTheSessionToken(string hello, bool expected) =>
        Assert.Equal(expected, DapServer.IsValidHello(hello, "abc123"));

    [Fact]
    public void ParseVariablesAndEvaluateResolveSnapshotPaths()
    {
        using var document = JsonDocument.Parse("""
            {"type":"stopped","variables":[
              {"name":"user","type":"User","value":"User { Name = Ana }","children":[
                {"name":"Name","type":"Text","value":"\"Ana\"","children":[]},
                {"name":"Scores","type":"List<Int>","value":"[7, 9]","children":[
                  {"name":"[0]","type":"Int","value":"7","children":[]},
                  {"name":"[1]","type":"Int","value":"9","children":[]}
                ]}
              ]},
              {"name":"count","type":"Int","value":"2","children":[]}
            ]}
            """);
        var variables = DapServer.ParseVariables(document.RootElement);

        Assert.Equal(2, variables.Count);
        Assert.True(DapServer.TryEvaluate(variables, "user.Scores[1]", out var score, out var scoreError));
        Assert.Null(scoreError);
        Assert.Equal("9", score!.Value);
        Assert.Equal("Int", score.Type);
        Assert.True(DapServer.TryEvaluate(variables, "\"hola\"", out var literal, out _));
        Assert.Equal("\"hola\"", literal!.Value);
        Assert.False(DapServer.TryEvaluate(variables, "user.Name()", out _, out var callError));
        Assert.Contains("calls and operators", callError, StringComparison.Ordinal);
        Assert.False(DapServer.TryEvaluate(variables, "missing", out _, out var missingError));
        Assert.Contains("missing", missingError, StringComparison.Ordinal);
        var (named, indexed) = DapServer.VariableCounts(variables[0].Children[1]);
        Assert.Equal(0, named);
        Assert.Equal(2, indexed);
    }

    [Fact]
    public async Task OversizedFrameIsRejectedBeforeReadingTheBody()
    {
        using var input = new MemoryStream(Encoding.ASCII.GetBytes($"Content-Length: {DapServer.MaxMessageBytes + 1}\r\n\r\n"));
        using var output = new MemoryStream();
        using var server = new DapServer(input, output);
        Assert.Equal(1, await server.RunAsync());
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task ACompilerWithoutAFolderComesFromThePath()
    {
        const string name = "vela-test-compiler";
        var original = Directory.GetCurrentDirectory();
        var working = Directory.CreateTempSubdirectory("vela-dap-").FullName;
        var file = Path.Combine(working, OperatingSystem.IsWindows() ? name + ".exe" : name);
        if (OperatingSystem.IsWindows())
        {
            File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), file);
        }
        else
        {
            await File.WriteAllTextAsync(file, "#!/bin/sh\n");
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        try
        {
            // The tests of this class run one after another, and the project has no other class.
            Directory.SetCurrentDirectory(working);
            var requests = Frame(new JsonObject
            {
                ["seq"] = 1,
                ["type"] = "request",
                ["command"] = "launch",
                ["arguments"] = new JsonObject { ["program"] = file, ["velaPath"] = name }
            }) + Frame(new JsonObject { ["seq"] = 2, ["type"] = "request", ["command"] = "configurationDone" })
                + Frame(new JsonObject { ["seq"] = 3, ["type"] = "request", ["command"] = "disconnect" });
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(requests));
            using var output = new MemoryStream();
            using var server = new DapServer(input, output);

            Assert.Equal(0, await server.RunAsync());

            var started = Assert.Single(ParseResponses(output), static item => (string?)item["command"] == "configurationDone");
            Assert.False((bool)started["success"]!);
            Assert.Contains("PATH", (string?)started["message"], StringComparison.Ordinal);
        }
        finally
        {
            Directory.SetCurrentDirectory(original);
            Directory.Delete(working, recursive: true);
        }
    }

    [Fact]
    public async Task InitializeAndSetBreakpointsRoundTrip()
    {
        var programPath = Path.Combine(Path.GetTempPath(), $"vela-dap-test-{Guid.NewGuid():N}.vela");
        File.WriteAllText(programPath, "fn main() -> Int {\n    return 1;\n}\n");
        try
        {
            var requests = new StringBuilder();
            requests.Append(Frame(new JsonObject
            {
                ["seq"] = 1,
                ["type"] = "request",
                ["command"] = "initialize",
                ["arguments"] = new JsonObject { ["adapterID"] = "vela" }
            }));
            requests.Append(Frame(new JsonObject
            {
                ["seq"] = 2,
                ["type"] = "request",
                ["command"] = "setBreakpoints",
                ["arguments"] = new JsonObject
                {
                    ["source"] = new JsonObject { ["path"] = programPath },
                    ["breakpoints"] = new JsonArray(new JsonObject { ["line"] = 2 }, new JsonObject { ["line"] = 99 })
                }
            }));
            requests.Append(Frame(new JsonObject
            {
                ["seq"] = 3,
                ["type"] = "request",
                ["command"] = "disconnect"
            }));

            using var input = new MemoryStream(Encoding.UTF8.GetBytes(requests.ToString()));
            using var output = new MemoryStream();
            using var server = new DapServer(input, output);
            var exit = await server.RunAsync();

            Assert.Equal(0, exit);
            var responses = ParseResponses(output);
            var initialize = Assert.Single(responses, static item => (string?)item["command"] == "initialize");
            Assert.True((bool)initialize["success"]!);
            Assert.True((bool)initialize["body"]!["supportsConfigurationDoneRequest"]!);
            var breakpoints = Assert.Single(responses, static item => (string?)item["command"] == "setBreakpoints");
            var entries = breakpoints["body"]!["breakpoints"]!.AsArray();
            Assert.True((bool)entries[0]!["verified"]!);
            Assert.False((bool)entries[1]!["verified"]!);
        }
        finally
        {
            File.Delete(programPath);
        }
    }

    private static string Frame(JsonObject message)
    {
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        return $"Content-Length: {body.Length.ToString(CultureInfo.InvariantCulture)}\r\n\r\n{Encoding.UTF8.GetString(body)}";
    }

    private static List<JsonObject> ParseResponses(MemoryStream output)
    {
        var text = Encoding.UTF8.GetString(output.ToArray());
        var responses = new List<JsonObject>();
        var index = 0;
        while (index < text.Length)
        {
            var headerEnd = text.IndexOf("\r\n\r\n", index, StringComparison.Ordinal);
            Assert.True(headerEnd >= 0);
            var header = text.AsSpan(index, headerEnd - index);
            var colon = header.IndexOf(':');
            var length = int.Parse(header[(colon + 1)..].Trim(), CultureInfo.InvariantCulture);
            var bodyStart = headerEnd + 4;
            responses.Add(JsonNode.Parse(text.Substring(bodyStart, length))!.AsObject());
            index = bodyStart + length;
        }

        return responses;
    }
}
