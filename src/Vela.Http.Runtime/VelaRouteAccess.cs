namespace Vela.Http;

/// <summary>Who can call a route: anybody, the users with a role, or the ones that its policies accept.</summary>
public sealed class VelaRouteAccess
{
    internal string? Role { get; private init; }

    internal bool IsAnonymous { get; private init; }

    internal Func<VelaHttpRequest, ValueTask<bool>>[] Policies { get; private init; } = [];

    /// <summary>A route that answers without a token, such as the one that gives them.</summary>
    public static readonly VelaRouteAccess Anonymous = new() { IsAnonymous = true };

    /// <summary>A route for the users with a role that every policy accepts.</summary>
    /// <param name="role">The role, or null when any user can call the route.</param>
    /// <param name="policies">Decide with the data of the request. They run in order, and the first refusal ends the request.</param>
    public static VelaRouteAccess For(string? role, params Func<VelaHttpRequest, ValueTask<bool>>[] policies)
    {
        ArgumentNullException.ThrowIfNull(policies);
        if (role is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(role);
        }

        return new() { Role = role, Policies = policies };
    }

    /// <summary>Adapts a policy that answers at once.</summary>
    public static Func<VelaHttpRequest, ValueTask<bool>> Policy(Func<VelaHttpRequest, bool> policy) => request => new(policy(request));

    /// <summary>Adapts a policy that waits, for example for a database.</summary>
    public static Func<VelaHttpRequest, ValueTask<bool>> PolicyAsync(Func<VelaHttpRequest, Task<bool>> policy) => request => new(policy(request));

    /// <summary>Gets whether the route needs to know the user.</summary>
    internal bool NeedsUser => Role is not null || Policies.Length > 0;
}
