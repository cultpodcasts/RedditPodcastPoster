using System.Text.RegularExpressions;
using Api.Models;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Podcasts;

namespace Api.Dtos.Mapping;

/// <summary>
/// The description shown on a discovery result card: when a matched podcast has a <c>DescriptionRegex</c>, its
/// <c>body</c> group replaces the description. The regex is only built by <see cref="DescriptionRegexTokens.Create"/>
/// (tokens, 2s timeout). With no regex, no match, or a timeout the full description is returned. Pure: the stored
/// result is never changed (query, #1831).
/// </summary>
public static class DiscoveryDescriptionRegex
{
    public static string? Apply(
        DiscoveryResult item,
        IReadOnlyDictionary<Guid, DiscoveryPodcastInfo>? podcastInfo)
    {
        if (podcastInfo == null || string.IsNullOrWhiteSpace(item.Description))
        {
            return item.Description;
        }

        foreach (var podcastId in item.MatchingPodcastIds)
        {
            if (!podcastInfo.TryGetValue(podcastId, out var podcast) ||
                string.IsNullOrWhiteSpace(podcast.DescriptionRegex))
            {
                continue;
            }

            try
            {
                var regex = DescriptionRegexTokens.Create(podcast.DescriptionRegex, item.EpisodeName, podcast.Name);
                if (regex == null)
                {
                    continue;
                }

                var match = regex.Match(item.Description);
                if (match.Success)
                {
                    var body = match.Groups["body"];
                    if (body.Success && !string.IsNullOrWhiteSpace(body.Value))
                    {
                        return body.Value.Trim();
                    }
                }
            }
            catch (Exception ex) when (ex is RegexMatchTimeoutException or ArgumentException)
            {
                // A pathological or invalid stored pattern leaves the description unchanged.
            }
        }

        return item.Description;
    }
}
