using System.Globalization;
using Api.Dtos.Mapping;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Podcasts;

namespace Api.Dtos.Extensions;

/// <summary>Shared GET mapping for the publisher and playable fields of news, TV and film.</summary>
public static class CatalogueDtoMapping
{
    /// <summary>Service ids from the parent's <c>indexing</c> block (empty when it has none).</summary>
    public static T WithServiceIds<T>(this T dto, CatalogueIndexingSource? indexing) where T : ServiceIdsDto
    {
        dto.YouTubeChannelId = indexing?.YouTubeChannelId ?? "";
        dto.YouTubePlaylistId = indexing?.YouTubePlaylistId ?? "";
        dto.YouTubePlaylistIdHistory = indexing?.YouTubePlaylistIdHistory?
            .Select(entry => new YouTubePlaylistIdHistoryEntryDto { Id = entry.Id, ReplacedAt = entry.ReplacedAt })
            .ToArray();
        dto.YouTubeIndexingHints = indexing?.CurrentYouTubeIndexingHints() is { } hints
            ? new YouTubeIndexingHintsDto
            {
                PlaylistId = hints.PlaylistId,
                LastFullWalk = hints.LastFullWalk,
                PlaylistItemCount = hints.PlaylistItemCount,
                UploadsCheckedThrough = hints.UploadsCheckedThrough,
                UploadsCheckedThroughVideoId = hints.UploadsCheckedThroughVideoId
            }
            : null;
        dto.SpotifyId = indexing?.SpotifyId ?? "";
        dto.AppleId = indexing?.AppleId;
        dto.IndexAllEpisodes = indexing?.IndexAllEpisodes ?? false;
        dto.TitleRegex = indexing?.TitleRegex ?? "";
        dto.DescriptionRegex = indexing?.DescriptionRegex ?? "";
        dto.EpisodeMatchRegex = indexing?.EpisodeMatchRegex ?? "";
        dto.EpisodeIncludeTitleRegex = indexing?.EpisodeIncludeTitleRegex ?? "";
        dto.IgnoreAllEpisodes = indexing?.IgnoreAllEpisodes;
        dto.BypassShortEpisodeChecking = indexing?.BypassShortEpisodeChecking;
        dto.AlwaysPromoteAsHero = indexing?.AlwaysPromoteAsHero;
        dto.MinimumDuration = indexing?.MinimumDuration?.ToString();
        dto.ReleaseAuthority = indexing?.ReleaseAuthority.ToDto();
        dto.YouTubePublicationDelay = indexing?.YouTubePublicationOffset is { } offset
            ? TimeSpan.FromTicks(offset).ToString("g")
            : "";
        dto.SkipEnrichingFromYouTube = indexing?.SkipEnrichingFromYouTube;
        return dto;
    }

    public static T WithPublisherFields<T>(this T dto, Publisher publisher) where T : PublisherFieldsDto
    {
        dto.Id = publisher.Id;
        dto.Name = publisher.Name;
        dto.PublisherName = publisher.PublisherName;
        dto.Description = publisher.Description;
        dto.Language = publisher.Language;
        dto.Removed = publisher.IsRemoved();
        dto.IndexRemoved = publisher.IsIndexRemoved() ? true : null;
        dto.TwitterHandle = publisher.TwitterHandle;
        dto.BlueskyHandle = publisher.BlueskyHandle;
        dto.HashTag = publisher.HashTag;
        dto.EnrichmentHashTags = publisher.EnrichmentHashTags;
        dto.SearchTerms = publisher.SearchTerms;
        dto.KnownTerms = publisher.KnownTerms;
        dto.DefaultSubject = publisher.DefaultSubject;
        dto.IgnoredSubjects = publisher.IgnoredSubjects;
        dto.IgnoredAssociatedSubjects = publisher.IgnoredAssociatedSubjects;
        dto.LatestReleased = publisher.LatestReleased;
        dto.LastIndexed = publisher.LastIndexed;
        return dto;
    }

    public static T WithPlayableFields<T>(this T dto, Playable playable) where T : PlayableFieldsDto
    {
        dto.Id = playable.Id;
        dto.Title = playable.Title;
        dto.Description = playable.Description;
        dto.Release = FormatRelease(playable.Release);
        dto.Duration = FormatDuration(playable.Length);
        dto.Explicit = playable.Explicit;
        dto.Ignored = playable.Ignored;
        dto.Removed = playable.Removed;
        dto.Posted = playable.Posted;
        dto.Tweeted = playable.Tweeted;
        dto.BlueskyPosted = playable.BlueskyPosted;
        dto.Subjects = [.. playable.Subjects];
        dto.SearchTerms = playable.SearchTerms;
        dto.HashTag = playable.HashTag;
        dto.Language = playable.Language;
        dto.Guests = playable.Guests;
        dto.Services = playable.Services.ToDtos();
        dto.AdditionalYouTube = YouTubeAlternateDtoMapping.ToDtos(playable.AdditionalYouTube);
        return dto;
    }

    /// <summary>
    /// Wire <c>release</c> from <see cref="CatalogueReleasePrecision"/>:
    /// <c>yyyy</c> (Year), <c>yyyy-MM-dd</c> (Date), or UTC
    /// <c>yyyy-MM-ddTHH:mm:ssZ</c> (DateTimeUtc, including midnight).
    /// </summary>
    public static string? FormatRelease(CatalogueRelease? release) =>
        release switch
        {
            null => null,
            { Precision: CatalogueReleasePrecision.Year } =>
                release.Year.ToString("D4", CultureInfo.InvariantCulture),
            { Precision: CatalogueReleasePrecision.Date } =>
                DateOnly.FromDateTime(release.ToSortUtc()).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            { Precision: CatalogueReleasePrecision.DateTimeUtc } =>
                release.ToSortUtc().ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'Z'", CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException(
                $"Unknown CatalogueReleasePrecision '{release.Precision}'.")
        };

    public static string FormatDuration(TimeSpan length) =>
        length.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture);
}
