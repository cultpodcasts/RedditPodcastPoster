using RedditPodcastPoster.Models.People;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.People.Resolvers;

namespace RedditPodcastPoster.People.Factories;

public interface IPersonFactory
{
    Person Create(
        string name,
        string[]? aliases = null,
        string? twitterHandle = null,
        string? blueskyHandle = null,
        string? sortName = null,
        bool isOrganization = false);
}

public class PersonFactory : IPersonFactory
{
    public Person Create(
        string name,
        string[]? aliases = null,
        string? twitterHandle = null,
        string? blueskyHandle = null,
        string? sortName = null,
        bool isOrganization = false)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentNullException(nameof(name));
        }

        var person = new Person(name.Trim())
        {
            IsOrganization = isOrganization,
            SortName = PersonSortNameResolver.ResolveForPersist(name.Trim(), sortName, isOrganization),
            Aliases = NormalizeAliases(aliases),
            TwitterHandle = NormalizeHandle(twitterHandle, SocialNetwork.Twitter),
            BlueskyHandle = NormalizeHandle(blueskyHandle)
        };
        // nameKey is always derived from Name — never from sortName.
        person.EnsureNameKey();
        return person;
    }

    /// <summary>With no network the handle only gets its @ (legacy callers). Delegates to <see cref="SocialHandle.Normalise"/> so every writer shares one rule (#1897).</summary>
    public static string? NormalizeHandle(string? handle, SocialNetwork? network = null)
    {
        if (string.IsNullOrWhiteSpace(handle))
        {
            return null;
        }

        var normalised = SocialHandle.Normalise(handle, network ?? SocialNetwork.Twitter);
        return string.IsNullOrEmpty(normalised) ? null : normalised;
    }

    private static string[]? NormalizeAliases(string[]? aliases)
    {
        if (aliases == null)
        {
            return null;
        }

        var normalized = aliases
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .ToArray();
        return normalized.Length == 0 ? null : normalized;
    }
}
