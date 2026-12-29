using Microsoft.AspNetCore.Mvc;

namespace Vela.Registry.Server;

/// <summary>A refused request: thrown by the services and written as <c>application/problem+json</c> with a stable code.</summary>
internal sealed class RegistryProblem(int status, string code, string detail, string? field = null) : Exception(detail)
{
    /// <summary>The code of a package with a mistake. Its text can repeat what the package contains.</summary>
    public const string InvalidPackageCode = "invalid_package";

    public int Status { get; } = status;

    public string Code { get; } = code;

    public string? Field { get; } = field;

    /// <summary>Gets how long to wait before the same request can succeed; sent as <c>Retry-After</c>.</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>Gets or sets the account that a refused sign-in was for. Only the log names it, never the answer.</summary>
    public string? Account { get; set; }

    public static RegistryProblem NotFound(string detail = "The resource does not exist.") => new(StatusCodes.Status404NotFound, "not_found", detail);

    public static RegistryProblem Invalid(string detail, string? field = null, string code = "invalid_request") =>
        new(StatusCodes.Status400BadRequest, code, detail, field);

    public static RegistryProblem InvalidPackage(string detail) => Invalid(detail, "package", InvalidPackageCode);

    public static RegistryProblem Forbidden(string code, string detail) => new(StatusCodes.Status403Forbidden, code, detail);

    public static RegistryProblem Conflict(string code, string detail, string? field = null) => new(StatusCodes.Status409Conflict, code, detail, field);

    public static RegistryProblem Unauthenticated(string detail = "Sign in to continue.") =>
        new(StatusCodes.Status401Unauthorized, "unauthenticated", detail);

    /// <summary>Refuses a sign-in with the same answer for an unknown account, a wrong password and one that just changed.</summary>
    public static RegistryProblem WrongSignIn() =>
        new(StatusCodes.Status401Unauthorized, "invalid_credentials", "The account or the password is not correct.");

    public IResult ToResult() => Create(Status, Code, Message, Field);

    public static IResult Create(int status, string code, string detail, string? field = null)
    {
        var problem = new ProblemDetails { Status = status, Detail = detail, Title = ReasonPhrase(status) };
        problem.Extensions["code"] = code;
        if (field is not null)
        {
            problem.Extensions["errors"] = new Dictionary<string, string[]> { [field] = [detail] };
        }

        return Results.Problem(problem);
    }

    private static string ReasonPhrase(int status) => Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status);
}
