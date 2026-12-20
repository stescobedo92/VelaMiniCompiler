using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vela.Packages;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var root = app.Configuration["RegistryRoot"]
    ?? Path.Combine(Directory.GetCurrentDirectory(), "registry-data");
Directory.CreateDirectory(root);

// Publishing is authenticated and immutable by default. Without a configured key the
// endpoint stays disabled, so a fresh registry can never be written to anonymously.
var publishApiKey = app.Configuration["Registry:ApiKey"] ?? app.Configuration["RegistryApiKey"];
var allowOverwrite = app.Configuration.GetValue("Registry:AllowOverwrite", false)
    || app.Configuration.GetValue("RegistryAllowOverwrite", false);
const long MaxUploadBytes = 32L * 1024 * 1024;

static bool HasValidApiKey(HttpRequest request, string expected)
{
    if (!request.Headers.TryGetValue("X-Vela-ApiKey", out var values) || values.Count != 1)
    {
        return false;
    }

    var provided = Encoding.UTF8.GetBytes(values[0] ?? string.Empty);
    var wanted = Encoding.UTF8.GetBytes(expected);
    return CryptographicOperations.FixedTimeEquals(provided, wanted);
}

// Route values become directory names, so "..", separators and device names must never reach Path.Combine.
static bool IsValidPackage(string name, string? version = null) =>
    VelaPackageName.IsValid(name) && (version is null || VelaPackageName.IsValidVersion(version));

app.MapGet("/search", (string? q, int? skip, int? take) =>
{
    var query = q ?? string.Empty;
    var skipValue = skip ?? 0;
    var takeValue = take ?? 20;
    if (query.Length > 128 || skipValue < 0 || takeValue is < 1 or > 100)
    {
        return Results.BadRequest();
    }

    var page = VelaRegistrySearchClient.SearchDirectory(root, query, skipValue, takeValue);
    return Results.Json(new { total = page.Total, results = page.Results });
});

app.MapGet("/packages/{name}/index.json", (string name) =>
{
    if (!IsValidPackage(name))
    {
        return Results.BadRequest();
    }

    var packageDirectory = Path.Combine(root, name);
    if (!Directory.Exists(packageDirectory))
    {
        return Results.NotFound();
    }

    var versions = Directory.GetDirectories(packageDirectory)
        .Select(Path.GetFileName)
        .Where(static version => !string.IsNullOrWhiteSpace(version))
        .OrderBy(static version => version, StringComparer.Ordinal)
        .ToArray();
    return Results.Json(new { name, versions });
});

app.MapGet("/packages/{name}/{version}/manifest.json", (string name, string version) =>
{
    if (!IsValidPackage(name, version))
    {
        return Results.BadRequest();
    }

    var packagePath = Path.Combine(root, name, version);
    var manifestPath = Path.Combine(packagePath, "manifest.json");
    if (File.Exists(manifestPath))
    {
        return Results.File(manifestPath, "application/json");
    }

    var tomlPath = Path.Combine(packagePath, "vela.toml");
    if (!File.Exists(tomlPath) && !File.Exists(Path.Combine(packagePath, $"package{VelaDependencyArchive.Extension}")))
    {
        return Results.NotFound();
    }

    return Results.Json(new VelaPackageManifest(name, version, VelaPackageKind.Library, new Dictionary<string, string>()));
});

app.MapGet("/packages/{name}/{version}/package.vlpkg", (string name, string version) =>
{
    if (!IsValidPackage(name, version))
    {
        return Results.BadRequest();
    }

    var archivePath = Path.Combine(root, name, version, $"package{VelaDependencyArchive.Extension}");
    return File.Exists(archivePath)
        ? Results.File(archivePath, "application/zip", $"package{VelaDependencyArchive.Extension}")
        : Results.NotFound();
});

app.MapGet("/tuf/root.json", () =>
{
    var path = Path.Combine(root, "tuf", "root.json");
    return File.Exists(path) ? Results.File(path, "application/json") : Results.NotFound();
});

// Every root version a client may have pinned, so it can walk rotations one signed step at a time (TUF §5.3).
app.MapGet("/tuf/{version:int}.root.json", (int version) =>
{
    if (version < 1)
    {
        return Results.BadRequest();
    }

    var path = Path.Combine(root, "tuf", version.ToString(CultureInfo.InvariantCulture) + ".root.json");
    return File.Exists(path) ? Results.File(path, "application/json") : Results.NotFound();
});

app.MapGet("/tuf/targets.json", () =>
{
    var path = Path.Combine(root, "tuf", "targets.json");
    return File.Exists(path) ? Results.File(path, "application/json") : Results.NotFound();
});

app.MapPost("/packages/{name}/{version}", async (string name, string version, HttpRequest request) =>
{
    if (string.IsNullOrEmpty(publishApiKey))
    {
        return Results.Json(
            new { error = "Publishing is disabled: configure Registry:ApiKey (environment Registry__ApiKey) on the server." },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    if (!HasValidApiKey(request, publishApiKey))
    {
        return Results.Json(new { error = "A valid X-Vela-ApiKey header is required to publish." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    if (!IsValidPackage(name, version))
    {
        return Results.BadRequest();
    }

    if (request.ContentLength is > MaxUploadBytes)
    {
        return Results.Json(new { error = $"Package archive exceeds the {MaxUploadBytes} byte limit." }, statusCode: StatusCodes.Status413PayloadTooLarge);
    }

    var packageDirectory = Path.Combine(root, name, version);
    var archivePath = Path.Combine(packageDirectory, $"package{VelaDependencyArchive.Extension}");
    if (!allowOverwrite && File.Exists(archivePath))
    {
        return Results.Json(
            new { error = $"Package '{name}' version '{version}' is already published and cannot be overwritten." },
            statusCode: StatusCodes.Status409Conflict);
    }

    Directory.CreateDirectory(packageDirectory);
    var tempArchivePath = Path.Combine(packageDirectory, $".upload-{Guid.NewGuid():N}.tmp");
    var inspectDirectory = Path.Combine(packageDirectory, $".inspect-{Guid.NewGuid():N}");
    try
    {
        // Stream to a temp file with a hard byte cap; the body is never trusted at its declared length.
        long received = 0;
        var buffer = new byte[81_920];
        await using (var temp = new FileStream(tempArchivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            int read;
            while ((read = await request.Body.ReadAsync(buffer)) > 0)
            {
                received += read;
                if (received > MaxUploadBytes)
                {
                    return Results.Json(new { error = $"Package archive exceeds the {MaxUploadBytes} byte limit." }, statusCode: StatusCodes.Status413PayloadTooLarge);
                }

                await temp.WriteAsync(buffer.AsMemory(0, read));
            }
        }

        if (received == 0)
        {
            return Results.BadRequest();
        }

        // The archive must unpack safely and its manifest must match the route it is published under.
        VelaPackageManifest manifest;
        try
        {
            VelaDependencyArchive.Unpack(tempArchivePath, inspectDirectory);
            manifest = VelaPackageManifest.FromToml(Path.Combine(inspectDirectory, "vela.toml"));
        }
        catch (Exception exception) when (exception is VelaDependencyArchiveException or InvalidDataException or FormatException or InvalidOperationException or IOException)
        {
            return Results.Json(new { error = $"Invalid package archive: {exception.Message}" }, statusCode: StatusCodes.Status400BadRequest);
        }

        if (!string.Equals(manifest.Name, name, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(manifest.Version, version, StringComparison.Ordinal))
        {
            return Results.Json(
                new { error = $"Archive manifest '{manifest.Name}' version '{manifest.Version}' does not match the publish route." },
                statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            File.Move(tempArchivePath, archivePath, overwrite: allowOverwrite);
        }
        catch (IOException) when (!allowOverwrite && File.Exists(archivePath))
        {
            return Results.Json(
                new { error = $"Package '{name}' version '{version}' is already published and cannot be overwritten." },
                statusCode: StatusCodes.Status409Conflict);
        }

        await File.WriteAllTextAsync(
            Path.Combine(packageDirectory, "manifest.json"),
            JsonSerializer.Serialize(manifest));
        return Results.Created($"/packages/{name}/{version}/manifest.json", manifest);
    }
    finally
    {
        try
        {
            File.Delete(tempArchivePath);
        }
        catch (IOException)
        {
            // A leftover upload temp file must not hide the publish result.
        }

        try
        {
            if (Directory.Exists(inspectDirectory))
            {
                Directory.Delete(inspectDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
});

Console.WriteLine($"Vela registry listening with root '{root}'");
app.Run();
