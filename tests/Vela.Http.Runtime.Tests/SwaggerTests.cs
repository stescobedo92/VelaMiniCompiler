using System.Text.Json;
using Vela.Http;
using Xunit;

namespace Vela.Http.Runtime.Tests;

public sealed class SwaggerTests
{
    [Fact]
    public void OpenApiDocument_UsesRouteDescriptionsAndBearerSecurity()
    {
        var server = VelaHttp.CreateServer("127.0.0.1", 0);
        VelaHttp.UseSwagger(server, "Orders API", "v1", "Order operations.");
        VelaHttp.DescribeRoute(
            server,
            "POST",
            "/orders",
            "Create order",
            "Creates an order.",
            "Orders",
            "{\"item\":\"book\"}",
            "{\"id\":42}",
            requiresBearerAuthorization: true);
        VelaHttp.Post(server, "/orders", static body => body);
        VelaHttp.Get(server, "/health", static () => "{\"ok\":true}");

        using var document = JsonDocument.Parse(server.BuildOpenApiDocument());
        var root = document.RootElement;
        Assert.Equal("3.0.3", root.GetProperty("openapi").GetString());
        Assert.Equal("Orders API", root.GetProperty("info").GetProperty("title").GetString());
        var operation = root.GetProperty("paths").GetProperty("/orders").GetProperty("post");
        Assert.Equal("Create order", operation.GetProperty("summary").GetString());
        Assert.Equal("{\"item\":\"book\"}", operation.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("example").GetString());
        Assert.True(operation.GetProperty("security")[0].TryGetProperty("BearerAuth", out _));
        Assert.Equal("bearer", root.GetProperty("components").GetProperty("securitySchemes").GetProperty("BearerAuth").GetProperty("scheme").GetString());
    }

    [Fact]
    public void SwaggerEndpoints_ServeOfflineUiAndJson()
    {
        var server = VelaHttp.CreateServer("127.0.0.1", 0);
        VelaHttp.UseSwagger(server, "Catalog", "2026-01", string.Empty);
        VelaHttp.Get(server, "/items", static () => "[]");
        var port = VelaHttp.Start(server);
        try
        {
            var json = VelaHttpClient.Send("GET", $"http://127.0.0.1:{port}/swagger/v1/swagger.json", null, string.Empty, timeoutMs: 10000);
            Assert.Equal(200, json.StatusCode);
            Assert.Contains("\"/items\"", json.Body, StringComparison.Ordinal);
            Assert.Contains("Cache-Control: no-store", json.Headers, StringComparison.OrdinalIgnoreCase);

            var ui = VelaHttpClient.Send("GET", $"http://127.0.0.1:{port}/swagger", null, string.Empty, timeoutMs: 10000);
            Assert.Equal(200, ui.StatusCode);
            Assert.Contains("Swagger</b> UI", ui.Body, StringComparison.Ordinal);
            Assert.Contains("/swagger/v1/swagger.json", ui.Body, StringComparison.Ordinal);
            Assert.Contains("Content-Security-Policy:", ui.Headers, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("[]", VelaHttp.ClientGet("127.0.0.1", port, "/items"));
        }
        finally
        {
            VelaHttp.Stop(server);
        }
    }

    [Fact]
    public void Swagger_RejectsReservedRouteConflictsAndLateEnablement()
    {
        var conflicting = VelaHttp.CreateServer("127.0.0.1", 0);
        VelaHttp.Get(conflicting, "/swagger", static () => "custom");
        Assert.Throws<InvalidOperationException>(() => VelaHttp.UseSwagger(conflicting, "Api", "v1", string.Empty));

        var server = VelaHttp.CreateServer("127.0.0.1", 0);
        VelaHttp.UseSwagger(server, "Api", "v1", string.Empty);
        Assert.Throws<InvalidOperationException>(() => VelaHttp.Get(server, "/swagger/v1/swagger.json", static () => "custom"));
        _ = VelaHttp.Start(server);
        try
        {
            Assert.Throws<InvalidOperationException>(() => VelaHttp.UseSwagger(server, "Api", "v2", string.Empty));
        }
        finally
        {
            VelaHttp.Stop(server);
        }
    }
}
