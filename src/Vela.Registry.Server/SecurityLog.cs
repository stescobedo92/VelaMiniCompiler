using System.Globalization;

namespace Vela.Registry.Server;

/// <summary>
/// Writes who changed accounts and packages, from which address, and what was refused. Passwords, codes, tokens and emails
/// never reach it, nor the name typed in a sign-in without an account, because some people type their password there.
/// </summary>
internal sealed partial class SecurityLog(ILogger<SecurityLog> logger, TimeProvider clock)
{
    /// <summary>How many requests over the limits are written each minute. The next line says how many were not.</summary>
    internal const int MaxLimitedPerMinute = 10;

    private const int MaxDetailLength = 300;

    private readonly Lock _gate = new();
    private long _minute;
    private int _written;
    private long _omitted;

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

    /// <summary>Records a refused change: of an account or a package, or with data that breaks a rule.</summary>
    public void Refused(HttpContext context, RegistryProblem problem)
    {
        // A refused read changes nothing, and it can be repeated many more times a minute than a write.
        if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
        {
            return;
        }

        // Two of the refusals of credentials only ask for the next step. The rest are mostly mistakes, but also what somebody
        // who looks for a weakness leaves.
        var level = problem.Code is not ("two_factor_required" or "password_required")
            && (problem.Status is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden or StatusCodes.Status429TooManyRequests
                    or StatusCodes.Status507InsufficientStorage
                || problem.Code is "invalid_credentials" or "invalid_code")
            ? LogLevel.Warning
            : LogLevel.Information;
        // What does not exist is a name that somebody typed, and a wrong package can have any text. Both can be an email.
        var repeatsInput = problem.Status == StatusCodes.Status404NotFound || problem.Code == RegistryProblem.InvalidPackageCode;
        Write(context, level, problem.Code, problem.Account, repeatsInput ? "-" : problem.Message);
    }

    /// <summary>
    /// Records a request over the limits of its client. They can be thousands, so only a few of each minute are written: the
    /// log keeps a size and still shows that somebody insists.
    /// </summary>
    public void Limited(HttpContext context)
    {
        long omitted;
        lock (_gate)
        {
            var minute = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
            if (minute != _minute)
            {
                (_minute, _written) = (minute, 0);
            }

            if (_written == MaxLimitedPerMinute)
            {
                _omitted++;
                return;
            }

            _written++;
            (omitted, _omitted) = (_omitted, 0);
        }

        Write(
            context, LogLevel.Warning, "rate_limited", account: null,
            omitted == 0 ? "Too many requests." : string.Create(CultureInfo.InvariantCulture, $"Too many requests. {omitted} more before this one are not listed."));
    }

    private void Write(HttpContext context, LogLevel level, string code, string? account, string detail)
    {
        if (!logger.IsEnabled(level))
        {
            return;
        }

        // The route and not the path, which can contain anything. Without a route the method can also be any text.
        var caller = context.Features.Get<Caller>();
        var client = Client(context);
        var request = context.GetEndpoint() is RouteEndpoint route ? $"{context.Request.Method} {route.RoutePattern.RawText}" : "-";
        detail = OneLine(detail.Length <= MaxDetailLength ? detail : detail[..MaxDetailLength] + "...");
        LogRefused(logger, level, code, account ?? caller?.Handle ?? "-", caller?.KeyId ?? "-", client, request, detail);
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
