using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;

namespace Vela.Registry.Server;

internal sealed record HealthResponse(string Status);

internal sealed record SiteResponse(string Name, string PublicUrl, string SourceUrl, string TufRootFingerprint, string Registration, long MaxPackageBytes);

internal sealed record StatsResponse(long Packages, long Versions, long Owners, long Downloads, long DownloadsLast24Hours, long DownloadsLast30Days);

internal sealed record Page<T>(long Total, IReadOnlyList<T> Items);

internal record PackageSummary
{
    public required string Id { get; init; }

    public required string Version { get; init; }

    public required string? Title { get; init; }

    public required string? Summary { get; init; }

    public required IReadOnlyList<string> Authors { get; init; }

    public required IReadOnlyList<string> Owners { get; init; }

    public required IReadOnlyList<string> Tags { get; init; }

    public required string? License { get; init; }

    public required string Kind { get; init; }

    public required IReadOnlyList<string> Targets { get; init; }

    public required long TotalDownloads { get; init; }

    public required bool Verified { get; init; }

    public required bool Prerelease { get; init; }

    public required bool Deprecated { get; init; }

    public required bool HasIcon { get; init; }

    public required bool Listed { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset UpdatedAt { get; init; }
}

internal sealed record PackageDetail : PackageSummary
{
    public required IReadOnlyList<VersionEntry> Versions { get; init; }

    public required PackageVersion Latest { get; init; }
}

internal sealed record VersionEntry(
    string Version, DateTimeOffset PublishedAt, long Downloads, bool Prerelease, bool Listed, bool Deprecated, long Size);

internal sealed record PackageVersion
{
    public required string Id { get; init; }

    public required string Version { get; init; }

    public required string? Title { get; init; }

    public required string? Summary { get; init; }

    public required string? Description { get; init; }

    public required IReadOnlyList<string> Authors { get; init; }

    public required IReadOnlyList<string> Owners { get; init; }

    public required IReadOnlyList<string> Tags { get; init; }

    public required string? License { get; init; }

    public required string Kind { get; init; }

    public required IReadOnlyList<string> Targets { get; init; }

    public required string? ProjectUrl { get; init; }

    public required string? RepositoryUrl { get; init; }

    public required string? ReleaseNotes { get; init; }

    public required string? Readme { get; init; }

    public required IReadOnlyList<DependencyEntry> Dependencies { get; init; }

    public required DateTimeOffset PublishedAt { get; init; }

    public required string PublishedBy { get; init; }

    public required long Downloads { get; init; }

    public required long Size { get; init; }

    public required string Sha256 { get; init; }

    public required bool Listed { get; init; }

    public required bool Prerelease { get; init; }

    public required bool HasIcon { get; init; }

    public required DeprecationInfo? Deprecation { get; init; }

    public required string DownloadUrl { get; init; }
}

internal sealed record DependencyEntry(string Id, string Range);

internal sealed record DeprecationInfo(string Reason, string? Message, string? AlternateId);

internal sealed record DownloadHistory(IReadOnlyList<DailyDownloads> Daily, IReadOnlyList<VersionDownloads> Versions);

internal sealed record DailyDownloads(string Date, long Downloads);

internal sealed record VersionDownloads(string Version, long Downloads);

internal sealed record OwnerProfile(
    string Handle, string? DisplayName, string? Bio, string? Website, DateTimeOffset CreatedAt, long Packages, long Downloads);

internal sealed record OwnerEntry(string Handle, string? DisplayName);

internal sealed record PublishedPackage(string Id, string Version, string Url);

internal sealed record MeResponse(
    string Handle, string? DisplayName, string Email, string? Bio, string? Website, bool IsAdmin, bool TwoFactorEnabled);

internal sealed record RegisterRequest(string? Handle, string? Email, string? Password);

internal sealed record LoginRequest(string? Login, string? Password, string? Code);

internal sealed record ProfileRequest(string? DisplayName, string? Bio, string? Website);

/// <param name="CurrentPassword">The password to replace.</param>
/// <param name="NewPassword">The new password.</param>
/// <param name="RevokeApiKeys">Whether to delete every API key as well: yes, unless it is <see langword="false"/>.</param>
internal sealed record PasswordRequest(string? CurrentPassword, string? NewPassword, bool? RevokeApiKeys);

/// <param name="Code">A code of the authenticator app.</param>
/// <param name="Password">The account's password; needed when the sign-in is not recent.</param>
internal sealed record EnableTwoFactorRequest(string? Code, string? Password);

internal sealed record DisableTwoFactorRequest(string? Password, string? Code);

internal sealed record TwoFactorSetup(string Secret, string OtpauthUri);

internal sealed record RecoveryCodes([property: JsonPropertyName("recoveryCodes")] IReadOnlyList<string> Codes);

/// <param name="Name">What the key is for.</param>
/// <param name="Scopes">What it may do.</param>
/// <param name="Pattern">The packages it is valid for.</param>
/// <param name="ExpiresInDays">Its lifetime.</param>
/// <param name="Password">The account's password; needed when the sign-in is not recent.</param>
internal sealed record ApiKeyRequest(string? Name, IReadOnlyList<string>? Scopes, string? Pattern, int? ExpiresInDays, string? Password);

internal record ApiKeyResponse(
    string Id, string Name, IReadOnlyList<string> Scopes, string Pattern, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? LastUsedAt);

internal sealed record CreatedApiKey(
    string Id, string Name, IReadOnlyList<string> Scopes, string Pattern, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? LastUsedAt, string Secret)
    : ApiKeyResponse(Id, Name, Scopes, Pattern, CreatedAt, ExpiresAt, LastUsedAt);

/// <param name="Id">Names the session in this API; it is not its token.</param>
/// <param name="CreatedAt">When the account signed in.</param>
/// <param name="ExpiresAt">When it ends if nobody uses it again.</param>
/// <param name="Current">Whether the request came from this session.</param>
internal sealed record SessionResponse(string Id, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, bool Current);

/// <param name="Password">The account's password; needed when the sign-in is not recent.</param>
internal sealed record ConfirmationRequest(string? Password);

internal sealed record InvitationResponse(string PackageId, string InvitedBy, DateTimeOffset CreatedAt);

internal sealed record PendingInvitation(string Handle, string InvitedBy, DateTimeOffset CreatedAt);

internal sealed record ListingRequest(bool? Listed);

internal sealed record DeprecationRequest(string? Reason, string? Message, string? AlternateId);

internal sealed record HandleRequest(string? Handle);

internal sealed record ReportRequest(string? Reason, string? Message);

internal sealed record ReportResponse(long Id, string PackageId, string Reason, string Message, string ReportedBy, DateTimeOffset CreatedAt);

internal sealed record PrefixEntry(string? Prefix, string? Owner);

internal sealed record ServiceIndex(string Version, IReadOnlyList<ServiceResource> Resources);

internal sealed record ServiceResource([property: JsonPropertyName("@id")] string Id, [property: JsonPropertyName("@type")] string Type);

internal sealed record RestoreIndex(string Name, IReadOnlyList<string> Versions);

internal sealed record RestoreManifest(string Name, string Version, string Kind, IReadOnlyDictionary<string, string> Dependencies);

internal sealed record RestoreSearchPage(long Total, IReadOnlyList<RestoreSearchResult> Results);

internal sealed record RestoreSearchResult(string Name, string Version, string Kind, IReadOnlyList<string> Versions);

/// <summary>Source-generated metadata for every request and response body.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(HealthResponse))]
[JsonSerializable(typeof(SiteResponse))]
[JsonSerializable(typeof(StatsResponse))]
[JsonSerializable(typeof(Page<PackageSummary>))]
[JsonSerializable(typeof(Page<ReportResponse>))]
[JsonSerializable(typeof(PackageDetail))]
[JsonSerializable(typeof(PackageVersion))]
[JsonSerializable(typeof(DownloadHistory))]
[JsonSerializable(typeof(OwnerProfile))]
[JsonSerializable(typeof(IReadOnlyList<OwnerEntry>))]
[JsonSerializable(typeof(PublishedPackage))]
[JsonSerializable(typeof(MeResponse))]
[JsonSerializable(typeof(RegisterRequest))]
[JsonSerializable(typeof(LoginRequest))]
[JsonSerializable(typeof(ProfileRequest))]
[JsonSerializable(typeof(PasswordRequest))]
[JsonSerializable(typeof(EnableTwoFactorRequest))]
[JsonSerializable(typeof(DisableTwoFactorRequest))]
[JsonSerializable(typeof(TwoFactorSetup))]
[JsonSerializable(typeof(RecoveryCodes))]
[JsonSerializable(typeof(ApiKeyRequest))]
[JsonSerializable(typeof(IReadOnlyList<ApiKeyResponse>))]
[JsonSerializable(typeof(CreatedApiKey))]
[JsonSerializable(typeof(IReadOnlyList<SessionResponse>))]
[JsonSerializable(typeof(ConfirmationRequest))]
[JsonSerializable(typeof(IReadOnlyList<InvitationResponse>))]
[JsonSerializable(typeof(IReadOnlyList<PendingInvitation>))]
[JsonSerializable(typeof(ListingRequest))]
[JsonSerializable(typeof(DeprecationRequest))]
[JsonSerializable(typeof(HandleRequest))]
[JsonSerializable(typeof(ReportRequest))]
[JsonSerializable(typeof(PrefixEntry))]
[JsonSerializable(typeof(IReadOnlyList<PrefixEntry>))]
[JsonSerializable(typeof(ServiceIndex))]
[JsonSerializable(typeof(RestoreIndex))]
[JsonSerializable(typeof(RestoreManifest))]
[JsonSerializable(typeof(RestoreSearchPage))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(ProblemDetails))]
[JsonSerializable(typeof(Dictionary<string, string[]>))]
internal sealed partial class RegistryJsonContext : JsonSerializerContext;
