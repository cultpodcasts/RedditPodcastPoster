using RedditPodcastPoster.Models.Podcasts;
using DomainPodcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace Api.Dtos.Extensions;

public static class PodcastExtension
{
    public static PodcastDto ToDto(this DomainPodcast podcast, bool hasBbcSoundsEpisode = false)
    {
        return new PodcastDto
        {
            Id = podcast.Id,
            Name = podcast.Name,
            Language = podcast.Language,
            SearchTerms = podcast.SearchTerms,
            Removed = podcast.Removed,
            IndexAllEpisodes = podcast.IndexAllEpisodes,
            BypassShortEpisodeChecking = podcast.BypassShortEpisodeChecking,
            AlwaysPromoteAsHero = podcast.AlwaysPromoteAsHero,
            CarriesFilms = podcast.CarriesFilms,
            DeclinedFilmIds = podcast.DeclinedFilmIds?.ToArray(),
            IndexRemoved = podcast.IsIndexRemoved() ? true : null,
            ReleaseAuthority = podcast.ReleaseAuthority,
            PrimaryPostService = podcast.PrimaryPostService,
            SpotifyId = podcast.SpotifyId,
            AppleId = podcast.AppleId,
            BbcSoundsBrandPid = string.IsNullOrWhiteSpace(podcast.BbcSoundsBrandPid)
                ? null
                : podcast.BbcSoundsBrandPid,
            HasBbcSoundsEpisode = hasBbcSoundsEpisode,
            YouTubePublishingDelayTimeSpan = podcast.YouTubePublicationOffset.HasValue
                ? TimeSpan.FromTicks(podcast.YouTubePublicationOffset.Value).ToString("g")
                : string.Empty,
            SkipEnrichingFromYouTube = podcast.SkipEnrichingFromYouTube,
            TwitterHandle = podcast.TwitterHandle,
            BlueskyHandle = podcast.BlueskyHandle ?? string.Empty,
            TitleRegex = podcast.TitleRegex,
            DescriptionRegex = podcast.DescriptionRegex,
            EpisodeMatchRegex = podcast.EpisodeMatchRegex,
            EpisodeIncludeTitleRegex = podcast.EpisodeIncludeTitleRegex,
            DefaultSubject = podcast.DefaultSubject,
            IgnoreAllEpisodes = podcast.IgnoreAllEpisodes ?? false,
            YouTubeChannelId = podcast.YouTubeChannelId,
            YouTubePlaylistId = podcast.YouTubePlaylistId,
            AdditionalYouTubeChannels = (podcast.AdditionalYouTubeChannels ?? [])
                .Select(c => new AdditionalYouTubeChannelDto
                {
                    YouTubeChannelId = c.YouTubeChannelId,
                    YouTubePlaylistId = c.YouTubePlaylistId
                })
                .ToArray(),
            AdditionalYouTubeChannelIds = (podcast.AdditionalYouTubeChannels ?? [])
                .Select(c => c.YouTubeChannelId)
                .ToArray(),
            YouTubePlaylistIdHistory = podcast.YouTubePlaylistIdHistory?.ToArray(),
            YouTubeIndexingHints = podcast.CurrentYouTubeIndexingHints()?.Copy(),
            IgnoredAssociatedSubjects = podcast.IgnoredAssociatedSubjects,
            IgnoredSubjects = podcast.IgnoredSubjects,
            KnownTerms = podcast.KnownTerms,
            MinimumDuration = podcast.MinimumDuration?.ToString(),
            HashTag = podcast.HashTag,
            EnrichmentHashTags = podcast.EnrichmentHashTags
        };
    }
}
