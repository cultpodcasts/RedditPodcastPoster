using System.Globalization;
using Api.Models;
using Api.Services;
using Api.Services.Episodes;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Text.HashTags;

namespace Api.Services.Catalogue;

/// <summary>
/// Applies the curator playable fields shared by news reports and TV-show episodes, and the parsing and
/// normalising rules films reuse. Validation runs before anything is applied, so a 400 leaves the item untouched.
/// </summary>
public static class PlayableChangeApplier
{
    public static bool TryValidate(Playable playable, PlayableFieldsChange change, out string? error)
    {
        if (!TryParseRelease(change.Release, AllowsYearOnly(playable), out _, out error) ||
            !TryParseDuration(change.Duration, out _, out error) ||
            (change.Services is not null && !PlayableServicesChangeApplier.TryValidate(change.Services, out error)) ||
            !YouTubeAlternateChangeApplier.TryValidate(
                playable,
                change.AdditionalYouTube,
                change.PromoteYouTubeId,
                YouTubeAlternateChangeApplier.ResultingPrimaryYouTubeId(playable, change.Services),
                YouTubeItemLabel(playable),
                rejectId: null,
                out error))
        {
            return false;
        }

        return true;
    }

    public static bool TryApply(
        Playable playable,
        PlayableFieldsChange change,
        out PostStatusChange postStatus,
        out string? error)
    {
        postStatus = PostStatusChange.None;
        if (!TryValidate(playable, change, out error) ||
            !TryParseRelease(change.Release, AllowsYearOnly(playable), out var release, out error) ||
            !TryParseDuration(change.Duration, out var length, out error))
        {
            return false;
        }

        postStatus = PostStatusApplier.Apply(
            playable, change.Posted, change.Tweeted, change.BlueskyPosted, change.UnBluesky, change.MarkUnTweeted);

        if (!string.IsNullOrWhiteSpace(change.Title))
        {
            playable.Title = change.Title.Trim();
        }

        if (change.Description != null)
        {
            playable.Description = change.Description;
        }

        if (release is not null)
        {
            playable.SetRelease(release);
        }

        if (length is not null)
        {
            playable.Length = length.Value;
        }

        if (change.Explicit != null)
        {
            playable.Explicit = change.Explicit.Value;
        }

        if (change.Ignored != null)
        {
            playable.Ignored = change.Ignored.Value;
        }

        if (change.Removed != null)
        {
            playable.Removed = change.Removed.Value;
        }

        if (change.Subjects != null)
        {
            playable.ApplyUserSubjects(change.Subjects);
        }

        if (change.SearchTerms != null)
        {
            playable.SearchTerms = NormaliseSearchTerms(change.SearchTerms);
        }

        if (change.HashTag != null)
        {
            playable.HashTag = NormaliseHashTag(change.HashTag);
        }

        if (change.Language != null)
        {
            playable.Language = EpisodeChangeApplier.NormaliseEpisodeLanguage(change.Language);
        }

        if (change.Guests != null)
        {
            playable.Guests = NormaliseGuests(change.Guests);
        }

        if (change.Services is not null)
        {
            playable.Services = PlayableServicesChangeApplier.Apply(playable.Services, change.Services);
            if (playable is ICatalogueYouTubeItem catalogueYouTube)
            {
                EpisodeServicePresence.SyncCatalogueYouTubeId(catalogueYouTube);
            }
        }

        YouTubeAlternateChangeApplier.Apply(playable, change.AdditionalYouTube, change.PromoteYouTubeId);

        return true;
    }

    /// <summary>
    /// Only a news report may be dated by its year alone (#2024): old broadcasts often have no known day. TV episodes
    /// keep a full date; films have their own route.
    /// </summary>
    private static bool AllowsYearOnly(Playable playable) => playable is NewsReport;

    private static string YouTubeItemLabel(Playable playable) =>
        playable is TvShowEpisode ? "TV episode" : "news report";

    /// <summary>
    /// <c>yyyy-MM-dd</c> → a date release. With <paramref name="allowYear"/> (films and news reports), <c>yyyy</c> → a year release.
    /// Null → no change.
    /// </summary>
    public static bool TryParseRelease(string? value, bool allowYear, out CatalogueRelease? release, out string? error)
    {
        release = null;
        error = null;
        if (value == null)
        {
            return true;
        }

        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
                out var date))
        {
            release = CatalogueRelease.FromDate(date);
            return true;
        }

        if (allowYear && value.Length == 4 &&
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year >= 1)
        {
            release = CatalogueRelease.FromYear(year);
            return true;
        }

        error = allowYear
            ? $"Invalid release '{value}': expected a year yyyy or a calendar date yyyy-MM-dd."
            : $"Invalid release '{value}': expected a calendar date yyyy-MM-dd.";
        return false;
    }

    /// <summary>Non-negative TimeSpan, e.g. <c>0:06:30</c>. Null or blank → no change.</summary>
    public static bool TryParseDuration(string? value, out TimeSpan? length, out string? error)
    {
        length = null;
        error = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        if (!TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var parsed) || parsed < TimeSpan.Zero)
        {
            error = $"Invalid duration '{value}': expected h:mm:ss.";
            return false;
        }

        length = parsed;
        return true;
    }

    /// <summary>Same as <c>EpisodeChangeApplier</c>: replace; [] clears to null; blanks dropped; names trimmed.</summary>
    public static string[]? NormaliseGuests(string[] guests) =>
        guests.Length > 0
            ? guests.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToArray()
            : null;

    /// <summary>"" clears; each comma-separated item is trimmed (<see cref="SearchTermsCsv"/>).</summary>
    public static string? NormaliseSearchTerms(string searchTerms) =>
        SearchTermsCsv.Trim(searchTerms) is { Length: > 0 } trimmed ? trimmed : null;

    /// <summary>"" clears; keeps only tokens permitted on both X and Bluesky.</summary>
    public static string? NormaliseHashTag(string hashTag) =>
        HashtagText.FilterPermittedStoredHashTagField(hashTag);
}
