using System.Net;
using System.Text.Json;
using Vela.Http;
using Vela.Runtime;
using Xunit;

namespace Vela.Http.Runtime.Tests;

public sealed class RequestRouteTests
{
    [Fact]
    public async Task RouteValuesQueryStringsAndHttpStatusArePreserved()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Route("POST", "/items/{id}", request =>
        {
            if (!request.ParamInt("id").HasValue || !request.QueryInt("n").HasValue || request.Header("X-Test") != "ok")
            {
                return VelaHttpResults.Response(400, "{}");
            }

            return VelaHttpResults.Created("/items/" + request.Param("id"), request.Body);
        });
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}") };
        client.DefaultRequestHeaders.Add("X-Test", "ok");
        using var body = new StringContent("{}");
        using var created = await client.PostAsync("/items/12?n=4", body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("/items/12", created.Headers.Location?.OriginalString);
        Assert.Equal("{}", await created.Content.ReadAsStringAsync());
        using var duplicate = await client.PostAsync("/items/12?n=4&n=3", null);
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
    }

    [Fact]
    public async Task ExceptionsAreRedactedAndBodyLimitsAreEnforced()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.SetMaxBodyBytes(256);
        server.Route("POST", "/fail", static _ => throw new InvalidOperationException("sensitive"));
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}") };
        using var failed = await client.PostAsync("/fail", null);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.DoesNotContain("sensitive", await failed.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using var body = new StringContent(new string('x', 257));
        using var oversized = await client.PostAsync("/fail", body);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
    }

    [Theory]
    [InlineData("/admin/users", "/admin/users")]
    [InlineData("/ADMIN/Users", "/admin/users")]
    [InlineData("/admin/users/", "/admin/users")]
    [InlineData("/%61dmin/users", "/admin/users")]
    [InlineData("/admin/users/Ada%20L", "/admin/users/Ada L")]
    [InlineData("/Admin/USERS/A%2Fb/", "/admin/users/A%2Fb")]
    public async Task AFilterSeesThePathAsTheProgramWroteIt(string sent, string expected)
    {
        var seen = "";
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Middleware(request =>
        {
            seen = request.Path;
            return request.Path.StartsWith("/admin/", StringComparison.Ordinal) ? Option.Some(VelaHttpResults.Response(403, "{}")) : default;
        });
        server.Route("GET", "/admin/users", static _ => VelaHttpResults.Response(200, "{}"));
        server.Route("GET", "/admin/users/{name}", static _ => VelaHttpResults.Response(200, "{}"));
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}") };
        using var response = await client.GetAsync(sent);
        Assert.Equal((HttpStatusCode.Forbidden, expected), (response.StatusCode, seen));
    }

    [Fact]
    public async Task ContractDescribesSchemasParametersAndSuccessStatus()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Route("POST", "/items/{id}", static _ => VelaHttpResults.Created("/items/1", "{}"));
        server.Contract("POST", "/items/{id}", 201, """{"type":"object"}""", """{"type":"object"}""");
        server.DescribeQueryInt("POST", "/items/{id}", "limit", 1, 30, 10);
        using var doc = JsonDocument.Parse(server.BuildOpenApiDocument());
        var op = doc.RootElement.GetProperty("paths").GetProperty("/items/{id}").GetProperty("post");
        Assert.Equal("id", op.GetProperty("parameters")[0].GetProperty("name").GetString());
        Assert.Equal(10, op.GetProperty("parameters")[1].GetProperty("schema").GetProperty("default").GetInt32());
        Assert.True(op.GetProperty("responses").GetProperty("201").GetProperty("headers").TryGetProperty("Location", out _));
        Assert.Equal("object", op.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("type").GetString());
    }

    [Fact]
    public async Task RejectsAmbiguousPathsAndUnsafeLocations()
    {
        await using var server = HttpServer.Create("127.0.0.1", 0);
        server.Route("GET", "/items/{id}", static _ => VelaHttpResults.Response(200, "{}"));
        Assert.Throws<VelaNetworkException>(() => server.Route("get", "/ITEMS/{name}", static _ => VelaHttpResults.Response(200, "{}")));
        Assert.Throws<VelaNetworkException>(() => VelaHttpResults.Created("//example.org/item", "{}"));
        Assert.Throws<VelaNetworkException>(() => VelaHttpResults.Created("/bad\r\nX-Test: value", "{}"));
        Assert.Throws<VelaNetworkException>(() => VelaHttpResults.Response(999, "{}"));
    }
}
