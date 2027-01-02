using Api.Services.Discovery;

namespace Api.Handlers;

public static class CuratorDisplayNameExtensions
{
    private const int MaxLength = 80;

    /// <summary>
    /// The display name Jon set for the caller (#2214), trimmed and capped. <c>null</c> when none is set. Only this
    /// claim is read: never the account's name or email.
    /// </summary>
    public static string? CuratorDisplayName(this IHandlerContext ctx)
    {
        var name = ctx.ClaimValues(DiscoveryPermissions.DisplayNameClaim) is [var first, ..] ? first : null;
        return name?.Length > MaxLength ? name[..MaxLength].TrimEnd() : name;
    }
}
