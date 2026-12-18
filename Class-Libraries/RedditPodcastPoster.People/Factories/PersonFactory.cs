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
            BlueskyHandle = NormalizeHandle(blueskyHandle, SocialNetwork.Bluesky)
        };
        // nameKey is always derived from Name — never from sortName.
        person.EnsureNameKey();
        return person;
    }

    /// <summary>Normalises one handle field with the rules of its <paramref name="network"/> (required, no default, so a Bluesky value can never be normalised with Twitter rules). Delegates to <see cref="SocialHandle.Normalise"/>; blank gives null (#1897).</summary>
    public static string? NormalizeHandle(string? handle, SocialNetwork network)
    {
        if (string.IsNullOrWhiteSpace(handle))
        {
            return null;
        }

        var normalised = SocialHandle.Normalise(handle, network);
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
