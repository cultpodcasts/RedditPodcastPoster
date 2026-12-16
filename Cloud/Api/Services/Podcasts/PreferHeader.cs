namespace Api.Services.Podcasts;

/// <summary>RFC 7240 <c>Prefer</c> header reading for the backlog confirm (#1842).</summary>
public static class PreferHeader
{
    public const string HeaderName = "Prefer";
    public const string RespondAsync = "respond-async";

    /// <summary>
    /// True when any Prefer value lists the <c>respond-async</c> preference: case-insensitive, among comma-separated
    /// preferences, with or without parameters (<c>respond-async;wait=5</c>). A parameter of another preference
    /// (<c>return=minimal; respond-async</c>) is not a preference.
    /// </summary>
    public static bool WantsRespondAsync(IEnumerable<string>? headerValues) =>
        headerValues is not null &&
        headerValues
            .SelectMany(value => value.Split(','))
            .Select(preference => preference.Split(';')[0].Split('=')[0].Trim())
            .Any(name => name.Equals(RespondAsync, StringComparison.OrdinalIgnoreCase));
}
