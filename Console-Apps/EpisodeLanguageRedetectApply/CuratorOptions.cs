namespace EpisodeLanguageRedetectApply;

/// <summary>Bound from the <c>curator</c> section. Not a record, so the token is never in a printed form of it.</summary>
public class CuratorOptions
{
    /// <summary>A fresh curator bearer token, from a user secret.</summary>
    public string? Token { get; set; }
}
