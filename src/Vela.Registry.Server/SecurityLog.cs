using System.Globalization;

namespace Vela.Registry.Server;

/// <summary>
/// Writes who changed accounts and packages, from which address, and what was refused. Passwords, codes, tokens and emails
/// never reach it, nor the name typed in a sign-in without an account, because some people type their password there.
/// </summary>
internal sealed partial class SecurityLog(ILogger<SecurityLog> logger)
{
    /// <summary>Records a change once it is saved.</summary>
    /// <param name="context">The request.</param>
    /// <param name="action">One of the names in <c>docs/registry-security.md</c>.</param>
    /// <param name="name">The package, prefix, key or session that changed. The registry keeps all of them in lower case.</param>
    /// <param name="detail">Its version or its owner.</param>
    /// <param name="account">The account, when the request began without one.</param>
    public void Changed(HttpContext context, string action, string? name = null, string? detail = null, string? account = null)
    {
        if (!logger.IsEnabled(LogLevel.Information))
        {
            return;
        }

        var caller = context.Features.Get<Caller>();
        var client = Client(context);
        var subject = OneLine(name is null ? "-" : detail is null ? name.ToLowerInvariant() : $"{name.ToLowerInvariant()} {detail}");
        LogChanged(logger, action, account ?? caller?.Handle ?? "-", caller?.KeyId ?? "-", client, subject);
    }

    /// <summary>Records a refusal that says something about the security of an account or a package.</summary>
    public void Refused(HttpContext context, RegistryProblem problem)
    {
        // Somebody who has not signed in, or whose session ended before the request, is nothing to record.
        var caller = context.Features.Get<Caller>();
        var anonymous = problem.Code == "unauthenticated" && caller is null && !context.Request.Headers.ContainsKey(RequestGuard.ApiKeyHeader);
        if (anonymous
            || !(problem.Status is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden or StatusCodes.Status429TooManyRequests
                || problem.Code is "invalid_credentials" or "invalid_code"))
        {
            return;
        }

        // These two only ask for the next step.
        var level = problem.Code is "two_factor_required" or "password_required" ? LogLevel.Information : LogLevel.Warning;
        if (!logger.IsEnabled(level))
        {
            return;
        }

        // The route and not the path, which can contain anything.
        var client = Client(context);
        var request = $"{context.Request.Method} {(context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "-"}";
        var detail = OneLine(problem.Message);
        LogRefused(logger, level, problem.Code, problem.Account ?? caller?.Handle ?? "-", caller?.KeyId ?? "-", client, request, detail);
    }

    private static string Client(HttpContext context) => context.Connection.RemoteIpAddress is { } address
        ? (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString()
        : "-";

    /// <summary>Keeps an event in one line that reads as it is written, whatever the request contains.</summary>
    private static string OneLine(string text) => string.Create(text.Length, text, static (target, source) =>
    {
        for (var index = 0; index < target.Length; index++)
        {
            target[index] = char.GetUnicodeCategory(source[index]) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? ' ' : source[index];
        }
    });

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "{Action} account={Account} key={Key} client={Client} subject={Subject}")]
    private static partial void LogChanged(ILogger logger, string action, string account, string key, string client, string subject);

    [LoggerMessage(EventId = 2, Message = "refused code={Code} account={Account} key={Key} client={Client} request={Request} detail={Detail}")]
    private static partial void LogRefused(ILogger logger, LogLevel level, string code, string account, string key, string client, string request, string detail);
}
