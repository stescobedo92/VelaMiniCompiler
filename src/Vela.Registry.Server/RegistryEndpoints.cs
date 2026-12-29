using System.Globalization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace Vela.Registry.Server;

/// <summary>Maps the HTTP contract to the services.</summary>
internal static class RegistryEndpoints
{
    public const string AuthPolicy = "auth";

    private const int EnvelopeBytes = 64 * 1024;
    private const string Immutable = "public, max-age=31536000, immutable";
    private static readonly string[] Reads = [HttpMethods.Get, HttpMethods.Head];

    public static void Map(WebApplication app)
    {
        MapRestore(app.MapGroup("/v3"));
        MapGallery(app.MapGroup("/api/v1"));
        MapAccount(app.MapGroup("/api/v1"));
        MapManagement(app.MapGroup("/api/v1"));
        // The multipart envelope needs some room; every other route keeps the small global limit. As metadata it applies
        // before any refusal, and Kestrel then reads the rest of a refused upload instead of resetting the connection.
        app.MapPut("/api/v2/package", PublishAsync)
            .WithMetadata(new BodyLimit(app.Services.GetRequiredService<RegistrySettings>().MaxPackageBytes + EnvelopeBytes));
        app.MapGet("/health", static (RegistryDatabase database) =>
        {
            database.Read(static session => session.Number("SELECT 1"));
            return new HealthResponse("healthy");
        }).DisableRateLimiting();
    }

    private static void MapRestore(RouteGroupBuilder group)
    {
        group.MapMethods("/index.json", Reads, static (RegistrySettings settings) => new ServiceIndex("3.0.0",
        [
            new(settings.PublicUrl + "/api/v2/package", "PackagePublish/2.0.0"),
            new(settings.PublicUrl + "/v3/", "PackageBaseAddress/3.0.0"),
            new(settings.PublicUrl + "/v3/search", "SearchQueryService/3.0.0"),
            new(settings.PublicUrl + "/v3/tuf/", "TufRepository/1.0.0"),
            new(settings.PublicUrl + "/packages/{id}/{version}", "PackageDetailsUriTemplate/5.1.0")
        ]));
        group.MapMethods("/search", Reads, static (PackageCatalog catalog, string? q, int? skip, int? take) =>
            catalog.RestoreSearch(q, Skip(skip), Take(take)));
        group.MapMethods("/packages/{id}/index.json", Reads, static (PackageCatalog catalog, string id) => catalog.RestoreIndex(id));
        group.MapMethods("/packages/{id}/{version}/manifest.json", Reads,
            static (PackageCatalog catalog, string id, string version) => catalog.RestoreManifest(id, version));
        group.MapMethods("/packages/{id}/{version}/package.vlpkg", Reads, static (HttpContext context, string id, string version) => Archive(context, id, version));
        group.MapMethods("/tuf/targets.json", Reads, static (HttpContext context, TargetsPublisher targets) =>
        {
            var current = targets.Current();
            context.Response.Headers.Vary = "Accept-Encoding";
            if (!AcceptsGzip(context.Request))
            {
                return Metadata(context, current.Content, current.ETag);
            }

            // A strong ETag names exact bytes, so the compressed document has its own.
            context.Response.Headers.ContentEncoding = "gzip";
            return Metadata(context, current.Compressed, string.Concat(current.ETag.AsSpan(0, current.ETag.Length - 1), "-gzip\""));
        });
        group.MapMethods("/tuf/root.json", Reads, static (HttpContext context, RegistryTrust trust) =>
            Metadata(context, trust.Roots[trust.Root.Version], $"\"root-{trust.Root.Fingerprint}\""));
        group.MapMethods("/tuf/{version}.root.json", Reads, static (HttpContext context, RegistryTrust trust, string version) =>
        {
            if (!int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                || number.ToString(CultureInfo.InvariantCulture) != version || !trust.Roots.TryGetValue(number, out var content))
            {
                throw RegistryProblem.NotFound("There is no such root version.");
            }

            context.Response.Headers.CacheControl = Immutable;
            return Results.Bytes(content, "application/json");
        });
    }

    private static void MapGallery(RouteGroupBuilder group)
    {
        group.MapGet("/site", static (RegistrySettings settings, RegistryTrust trust) => new SiteResponse(
            settings.Name, settings.PublicUrl, settings.SourceUrl, trust.Root.Fingerprint, settings.RegistrationOpen ? "open" : "closed", settings.MaxPackageBytes));
        group.MapGet("/stats", static (PackageCatalog catalog) => catalog.Stats());
        group.MapGet("/packages", static (PackageCatalog catalog, string? q, string? kind, string? target, bool? prerelease, string? sort, int? skip, int? take) =>
            catalog.Search(q, kind, target, prerelease ?? false, ReadSort(sort), Skip(skip), Take(take)));
        group.MapGet("/packages/autocomplete", static (PackageCatalog catalog, string? q) => catalog.Autocomplete(q));
        group.MapGet("/packages/{id}", static (PackageCatalog catalog, string id) => catalog.Detail(id));
        group.MapGet("/packages/{id}/dependents", static (PackageCatalog catalog, string id, int? skip, int? take) =>
            catalog.Dependents(id, Skip(skip), Take(take)));
        group.MapGet("/packages/{id}/downloads", static (PackageCatalog catalog, string id, int? days) =>
            catalog.Downloads(id, Math.Clamp(days ?? 30, 1, 365)));
        group.MapGet("/packages/{id}/owners", static (PackageManager packages, string id) => packages.Owners(id));
        group.MapGet("/packages/{id}/{version}", static (PackageCatalog catalog, string id, string version) => catalog.Version(id, version));
        group.MapMethods("/packages/{id}/{version}/download", Reads, static (HttpContext context, string id, string version) => Archive(context, id, version));
        group.MapMethods("/packages/{id}/{version}/icon", Reads, static (HttpContext context, PackageCatalog catalog, RegistrySettings settings, string id, string version) =>
        {
            var file = catalog.File(id, version);
            if (!file.HasIcon)
            {
                throw RegistryProblem.NotFound("The package has no icon.");
            }

            // The publisher chose these bytes: nothing in them may run, even when the address is opened directly.
            context.Response.Headers.ContentSecurityPolicy = RegistryApplication.ContentPolicy + "; sandbox";
            context.Response.Headers.CacheControl = Immutable;
            return Results.File(
                Path.Combine(PackagePublisher.VersionDirectory(settings, file.Name, file.Version), PackagePublisher.IconFile),
                "image/png", lastModified: file.PublishedAt, entityTag: new EntityTagHeaderValue($"\"icon-{file.Sha256}\""));
        });
        group.MapGet("/owners/{handle}", static (AccountService accounts, string handle) => accounts.Owner(handle));
    }

    private static void MapAccount(RouteGroupBuilder group)
    {
        var auth = group.MapGroup("/auth");
        auth.MapPost("/register", static async (HttpContext context, RequestGuard guard, AccountService accounts, SecurityLog log, RegisterRequest request) =>
        {
            guard.EnsureBrowserWrite(context);
            var account = await accounts.RegisterAsync(request, context.RequestAborted);
            log.Changed(context, "account-registered", account: account.Handle);
            await SignInAsync(context, guard, log, account);
            return Results.Json(accounts.Me(account.Id), RegistryJsonContext.Default.MeResponse, statusCode: StatusCodes.Status201Created);
        }).RequireRateLimiting(AuthPolicy);
        auth.MapPost("/login", static async (HttpContext context, RequestGuard guard, AccountService accounts, SecurityLog log, LoginRequest request) =>
        {
            guard.EnsureBrowserWrite(context);
            var account = await accounts.SignInAsync(request, ClientNetwork.Of(context), context.RequestAborted);
            await SignInAsync(context, guard, log, account);
            log.Changed(context, "signed-in", account: account.Handle);
            return accounts.Me(account.Id);
        }).RequireRateLimiting(AuthPolicy);
        auth.MapPost("/logout", static async (HttpContext context, RequestGuard guard, SecurityLog log) =>
        {
            if (await guard.SignOutAsync(context) is { } account)
            {
                log.Changed(context, "signed-out", account: account);
            }

            return Results.NoContent();
        });
        auth.MapGet("/me", static async (HttpContext context, RequestGuard guard, AccountService accounts) =>
            accounts.Me((await guard.RequireSessionAsync(context)).UserId));

        var account = group.MapGroup("/account");
        account.MapPut("/profile", static async (HttpContext context, RequestGuard guard, AccountService accounts, SecurityLog log, ProfileRequest request) =>
        {
            var caller = await guard.RequireSessionAsync(context);
            await accounts.UpdateProfileAsync(caller, request, context.RequestAborted);
            log.Changed(context, "profile-changed");
            return accounts.Me(caller.UserId);
        });
        account.MapPut("/password", static async (HttpContext context, RequestGuard guard, AccountService accounts, SecurityLog log, PasswordRequest request) =>
        {
            guard.WriteCookie(context, await accounts.ChangePasswordAsync(await guard.RequireSessionAsync(context), request, context.RequestAborted));
            log.Changed(context, "password-changed");
            return Results.NoContent();
        }).RequireRateLimiting(AuthPolicy);
        account.MapPost("/two-factor/setup", static async (HttpContext context, RequestGuard guard, AccountService accounts) =>
            await accounts.SetupTwoFactorAsync(await guard.RequireSessionAsync(context), context.RequestAborted));
        account.MapPost("/two-factor/enable", static async (HttpContext context, RequestGuard guard, AccountService accounts, SecurityLog log, EnableTwoFactorRequest request) =>
        {
            var (codes, token) = await accounts.EnableTwoFactorAsync(await guard.RequireSessionAsync(context), request, context.RequestAborted);
            guard.WriteCookie(context, token);
            log.Changed(context, "two-factor-enabled");
            return codes;
        }).RequireRateLimiting(AuthPolicy);
        account.MapPost("/two-factor/disable", static async (HttpContext context, RequestGuard guard, AccountService accounts, SecurityLog log, DisableTwoFactorRequest request) =>
        {
            guard.WriteCookie(context, await accounts.DisableTwoFactorAsync(await guard.RequireSessionAsync(context), request, context.RequestAborted));
            log.Changed(context, "two-factor-disabled");
            return Results.NoContent();
        }).RequireRateLimiting(AuthPolicy);
        account.MapGet("/packages", static async (HttpContext context, RequestGuard guard, PackageCatalog catalog) =>
            catalog.OwnedBy((await guard.RequireSessionAsync(context)).UserId));
        account.MapGet("/api-keys", static async (HttpContext context, RequestGuard guard, AccountService accounts) =>
            accounts.ApiKeys((await guard.RequireSessionAsync(context)).UserId));
        account.MapPost("/api-keys", static async (HttpContext context, RequestGuard guard, AccountService accounts, SecurityLog log, ApiKeyRequest request) =>
        {
            var (key, token) = await accounts.CreateApiKeyAsync(await guard.RequireSessionAsync(context), request, context.RequestAborted);
            guard.WriteCookie(context, token);
            log.Changed(context, "api-key-created", key.Id);
            return Results.Json(key, RegistryJsonContext.Default.CreatedApiKey, statusCode: StatusCodes.Status201Created);
        });
        account.MapDelete("/api-keys/{id}", static async (HttpContext context, RequestGuard guard, AccountService accounts, SecurityLog log, string id) =>
        {
            await accounts.DeleteApiKeyAsync(await guard.RequireSessionAsync(context), id, context.RequestAborted);
            log.Changed(context, "api-key-deleted", id);
            return Results.NoContent();
        });
        account.MapGet("/sessions", static async (HttpContext context, RequestGuard guard, AccountService accounts) =>
            accounts.Sessions(await guard.RequireSessionAsync(context)));
        account.MapPost("/sessions/{id}/end", static async (
            HttpContext context, RequestGuard guard, AccountService accounts, SecurityLog log, string id, ConfirmationRequest request) =>
        {
            guard.WriteCookie(context, await accounts.EndSessionAsync(await guard.RequireSessionAsync(context), id, request, context.RequestAborted));
            log.Changed(context, "session-ended", id);
            return Results.NoContent();
        });
        account.MapGet("/invitations", static async (HttpContext context, RequestGuard guard, PackageManager packages) =>
            packages.Invitations((await guard.RequireSessionAsync(context)).UserId));
        account.MapPost("/invitations/{id}/accept", static async (HttpContext context, RequestGuard guard, PackageManager packages, SecurityLog log, string id) =>
        {
            await packages.AnswerInvitationAsync(await guard.RequireSessionAsync(context), id, accept: true, context.RequestAborted);
            log.Changed(context, "invitation-accepted", id);
            return Results.NoContent();
        });
        account.MapPost("/invitations/{id}/decline", static async (HttpContext context, RequestGuard guard, PackageManager packages, SecurityLog log, string id) =>
        {
            await packages.AnswerInvitationAsync(await guard.RequireSessionAsync(context), id, accept: false, context.RequestAborted);
            log.Changed(context, "invitation-declined", id);
            return Results.NoContent();
        });
    }

    /// <summary>Opens a session, and records the ones that it ends.</summary>
    private static async Task SignInAsync(HttpContext context, RequestGuard guard, SecurityLog log, ProvenAccount account)
    {
        foreach (var (id, handle) in await guard.SignInAsync(context, account))
        {
            log.Changed(context, "session-ended", id, account: handle);
        }
    }

    private static void MapManagement(RouteGroupBuilder group)
    {
        group.MapPut("/packages/{id}/{version}/listing", static async (
            HttpContext context, RequestGuard guard, PackageManager packages, SecurityLog log, string id, string version, ListingRequest request) =>
        {
            await packages.SetListedAsync(await guard.RequireKeyOrSessionAsync(context), id, version, request, context.RequestAborted);
            log.Changed(context, request.Listed == true ? "version-listed" : "version-unlisted", id, version);
            return Results.NoContent();
        });
        group.MapPut("/packages/{id}/{version}/deprecation", static async (
            HttpContext context, RequestGuard guard, PackageManager packages, SecurityLog log, string id, string version, DeprecationRequest? request) =>
        {
            await packages.SetDeprecationAsync(await guard.RequireSessionAsync(context), id, version, request, context.RequestAborted);
            log.Changed(context, request is null ? "deprecation-removed" : "version-deprecated", id, version);
            return Results.NoContent();
        });
        group.MapPost("/packages/{id}/owners", static async (
            HttpContext context, RequestGuard guard, PackageManager packages, SecurityLog log, string id, HandleRequest request) =>
        {
            await packages.InviteAsync(await guard.RequireSessionAsync(context), id, request, context.RequestAborted);
            log.Changed(context, "owner-invited", id, request.Handle?.Trim().ToLowerInvariant());
            return Results.NoContent();
        });
        group.MapGet("/packages/{id}/invitations", static async (HttpContext context, RequestGuard guard, PackageManager packages, string id) =>
            packages.PendingInvitations(await guard.RequireSessionAsync(context), id));
        group.MapDelete("/packages/{id}/owners/{handle}", static async (
            HttpContext context, RequestGuard guard, PackageManager packages, SecurityLog log, string id, string handle) =>
        {
            await packages.RemoveOwnerAsync(await guard.RequireSessionAsync(context), id, handle, context.RequestAborted);
            log.Changed(context, "owner-removed", id, handle.Trim().ToLowerInvariant());
            return Results.NoContent();
        });
        group.MapPost("/packages/{id}/report", static async (
            HttpContext context, RequestGuard guard, PackageManager packages, SecurityLog log, string id, ReportRequest request) =>
        {
            await packages.ReportAsync(await guard.RequireSessionAsync(context), id, request, context.RequestAborted);
            log.Changed(context, "package-reported", id);
            return Results.NoContent();
        });

        var admin = group.MapGroup("/admin");
        admin.MapGet("/prefixes", static async (HttpContext context, RequestGuard guard, PackageManager packages) =>
        {
            await guard.RequireAdminAsync(context);
            return packages.Prefixes();
        });
        admin.MapPost("/prefixes", static async (HttpContext context, RequestGuard guard, PackageManager packages, SecurityLog log, PrefixEntry request) =>
        {
            var reserved = await packages.ReservePrefixAsync(await guard.RequireAdminAsync(context), request, context.RequestAborted);
            log.Changed(context, "prefix-reserved", reserved.Prefix, reserved.Owner);
            return Results.Json(reserved, RegistryJsonContext.Default.PrefixEntry, statusCode: StatusCodes.Status201Created);
        });
        admin.MapDelete("/prefixes/{prefix}", static async (HttpContext context, RequestGuard guard, PackageManager packages, SecurityLog log, string prefix) =>
        {
            await packages.ReleasePrefixAsync(await guard.RequireAdminAsync(context), prefix, context.RequestAborted);
            log.Changed(context, "prefix-released", prefix);
            return Results.NoContent();
        });
        admin.MapGet("/reports", static async (HttpContext context, RequestGuard guard, PackageManager packages, int? skip, int? take) =>
        {
            await guard.RequireAdminAsync(context);
            return packages.Reports(Skip(skip), Take(take));
        });
    }

    /// <summary>Accepts one multipart upload. The caller is authenticated before the first body byte is read.</summary>
    private static async Task<IResult> PublishAsync(
        HttpContext context, RequestGuard guard, UploadSlots slots, PackagePublisher publisher, SecurityLog log, RegistrySettings settings)
    {
        var caller = await guard.RequireKeyOrSessionAsync(context);
        using var slot = slots.Take(caller.UserId, ClientNetwork.Of(context));

        if (context.Request.ContentLength > settings.MaxPackageBytes + EnvelopeBytes)
        {
            // Nothing reads this body. Without the limit Kestrel discards it, for at most five seconds, so that a client
            // that is still sending can read the answer.
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodySize)
            {
                bodySize.MaxRequestBodySize = null;
            }

            throw PackagePublisher.TooLarge(settings);
        }

        if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var contentType)
            || !contentType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(contentType.Boundary) is not { Length: > 0 and <= 128 } boundary)
        {
            throw RegistryProblem.InvalidPackage("Send the archive as multipart/form-data in a field named 'package'.");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        limit.CancelAfter(settings.UploadTimeout);
        var reader = new MultipartReader(boundary.ToString(), context.Request.Body) { HeadersCountLimit = 8, HeadersLengthLimit = 8 * 1024 };
        try
        {
            while (await reader.ReadNextSectionAsync(limit.Token) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                    || HeaderUtilities.RemoveQuotes(disposition.Name) != "package")
                {
                    continue;
                }

                using var package = await publisher.StageAsync(section.Body, legacyArchive: false, limit.Token);
                await publisher.PublishAsync(caller, package, limit.Token);
                log.Changed(context, "version-published", package.Name, package.Version);
                var url = $"{settings.PublicUrl}/packages/{package.Name}/{package.Version}";
                context.Response.Headers.Location = url;
                return Results.Json(
                    new PublishedPackage(package.Name, package.Version, url), RegistryJsonContext.Default.PublishedPackage, statusCode: StatusCodes.Status201Created);
            }
        }
        catch (Exception exception) when (exception is InvalidDataException || (exception is IOException and not BadHttpRequestException && !context.RequestAborted.IsCancellationRequested
            && exception.Message.Contains("Unexpected end of Stream", StringComparison.Ordinal)))
        {
            throw RegistryProblem.InvalidPackage("The multipart body is malformed or incomplete.");
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            throw new RegistryProblem(
                StatusCodes.Status408RequestTimeout, "upload_timeout",
                string.Create(CultureInfo.InvariantCulture, $"The upload took more than {settings.UploadTimeout.TotalSeconds:0} seconds."));
        }

        throw RegistryProblem.InvalidPackage("The request has no field named 'package'.");
    }

    /// <summary>Sends an archive from disk. Only complete, first-time GET responses count as downloads.</summary>
    private static IResult Archive(HttpContext context, string id, string version)
    {
        var services = context.RequestServices;
        var file = services.GetRequiredService<PackageCatalog>().File(id, version);
        var headers = context.Request.Headers;
        if (HttpMethods.IsGet(context.Request.Method) && headers.Range.Count == 0 && headers.IfNoneMatch.Count == 0)
        {
            services.GetRequiredService<DownloadCounter>().Add(file.VersionId);
        }

        context.Response.Headers.CacheControl = Immutable;
        return Results.File(
            Path.Combine(PackagePublisher.VersionDirectory(services.GetRequiredService<RegistrySettings>(), file.Name, file.Version), PackagePublisher.ArchiveFile),
            "application/octet-stream", $"{file.Name}.{file.Version}.vpkg", file.PublishedAt, new EntityTagHeaderValue($"\"{file.Sha256}\""), enableRangeProcessing: true);
    }

    private static bool AcceptsGzip(HttpRequest request)
    {
        foreach (var encoding in request.GetTypedHeaders().AcceptEncoding)
        {
            if (encoding.Value.Equals("gzip", StringComparison.OrdinalIgnoreCase))
            {
                return encoding.Quality is not 0;
            }
        }

        return false;
    }

    private static IResult Metadata(HttpContext context, ReadOnlyMemory<byte> content, string etag)
    {
        context.Response.Headers.CacheControl = "no-cache";
        return Results.Bytes(content, "application/json", entityTag: new EntityTagHeaderValue(etag));
    }

    private static PackageSort ReadSort(string? sort) => sort switch
    {
        null or "" or "relevance" => PackageSort.Relevance,
        "downloads" => PackageSort.Downloads,
        "updated" => PackageSort.Updated,
        "created" => PackageSort.Created,
        _ => throw RegistryProblem.Invalid("Sort by relevance, downloads, updated or created.", "sort")
    };

    // A bounded offset keeps one request from walking the whole result.
    private static int Skip(int? skip) => Math.Clamp(skip ?? 0, 0, 10_000);

    private static int Take(int? take) => Math.Clamp(take ?? 20, 1, 100);

    private sealed record BodyLimit(long? MaxRequestBodySize) : IRequestSizeLimitMetadata;
}
