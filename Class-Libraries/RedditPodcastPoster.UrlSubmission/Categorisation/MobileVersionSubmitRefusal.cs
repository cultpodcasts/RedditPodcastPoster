using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Categorisation;

/// <summary>
/// Policy (Jon, 18 Dec 2026, #1892; YouTube-sourced only, #1910): submit and staged commit never create an episode
/// whose title carries the 📱 mobile-version indicator when the item is YouTube-sourced. It applies only on the create path: a submit that matches a stored episode is unaffected,
/// and nothing already stored is touched. When the podcast already holds the plain-titled twin the refusal names it.
/// See docs/mobile-version-titles.md.
/// </summary>
public static class MobileVersionSubmitRefusal
{
    public const string LogPrefix = "Mobile-version title refused:";

    /// <summary>The title the created episode would carry: the authority item's, as <c>EpisodeFactory</c> chooses it.</summary>
    public static string? TitleOf(CategorisedItem item) =>
        item.Authority switch
        {
            Service.Apple => item.ResolvedAppleItem?.EpisodeTitle,
            Service.Spotify => item.ResolvedSpotifyItem?.EpisodeTitle,
            Service.YouTube => item.ResolvedYouTubeItem?.EpisodeTitle,
            Service.Other => item.ResolvedNonPodcastServiceItem?.Title,
            _ => null
        };

    /// <summary>The resolved YouTube item's own title, or null when the item is not YouTube-sourced.</summary>
    public static string? YouTubeTitleOf(CategorisedItem item) => item.ResolvedYouTubeItem?.EpisodeTitle;

    /// <summary>
    /// True when the item is YouTube-sourced (it carries a resolved YouTube item, whatever the authority) and that
    /// YouTube item's own title carries 📱 (#1910). The 📱 marks a YouTube upload, so a Spotify-authority item whose
    /// Spotify title has 📱 but whose YouTube title does not is created as normal. Spotify / Apple / other items with
    /// no YouTube item are never refused.
    /// </summary>
    public static bool Applies(CategorisedItem item) => MobileVersionTitle.IsMobileVersion(YouTubeTitleOf(item));

    /// <summary>A rejected result that writes nothing. Call only when <see cref="Applies"/> is true.</summary>
    public static SubmitResult Refuse(CategorisedItem item)
    {
        var title = YouTubeTitleOf(item);
        var twin = item.MatchingPodcastEpisodes?.FirstOrDefault(e =>
            !e.Removed && MobileVersionTitle.IsPlainTwinTitle(title, e.Title));
        var message = twin == null
            ? $"This episode's title carries the {MobileVersionTitle.Indicator} mobile-version indicator, so it is not added."
            : $"This episode's title carries the {MobileVersionTitle.Indicator} mobile-version indicator, so it is not added. " +
              $"The plain-titled upload '{twin.Title}' (episode {twin.Id}) is already in the catalogue.";
        return new SubmitResult(
            SubmitResultState.None,
            SubmitResultState.None,
            Podcast: item.MatchingPodcast,
            Rejected: true,
            RejectionMessage: message);
    }
}
