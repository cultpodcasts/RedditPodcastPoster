using Microsoft.Extensions.Logging.Abstractions;
using FluentAssertions;
using RedditPodcastPoster.EpisodeLookup;
using SpotifyAPI.Web;
using RedditPodcastPoster.Episodes.Adapters;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Spotify.Enrichers;
using RedditPodcastPoster.PodcastServices.Spotify.Models;
using RedditPodcastPoster.PodcastServices.Spotify.Resolvers;
using RedditPodcastPoster.Text.Sanitisers;

namespace RedditPodcastPoster.PodcastServices.Spotify.Tests.BusinessRules.Enrichers;

/// <summary>
/// Spotify expensive-query side-effect rules — podcast flag persistence after FindEpisode.
/// </summary>
public class SpotifyExpensiveQuerySideEffectRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "When Spotify FindEpisode reports an expensive query, the side-effect sets " +
        "SpotifyEpisodesQueryIsExpensive on the podcast because the indexer must throttle future lookups.")]
    public async Task expensive_query_sets_podcast_flag()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        podcast.SpotifyEpisodesQueryIsExpensive = false;
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            podcast,
            DomainTestFixture.UtcDaysAgo(5),
            _fixture.CreateDuration(),
            _fixture.CreateTitle());
        EpisodeServicePresence.SetSpotifyIdentity(episode, null);
        EpisodeServicePresence.Upsert(episode, ServiceKeys.Spotify, null, null);
        var sut = CreateEnricher(isExpensiveQuery: true);

        // Act
        await sut.Enrich(
            new EnrichmentRequest(podcast, [episode], episode),
            new IndexingContext(),
            new EnrichmentContext());

        // Assert
        podcast.SpotifyEpisodesQueryIsExpensive.Should().BeTrue();
    }

    [Fact(DisplayName =
        "When Spotify FindEpisode reports a newest-first catalogue, the side-effect clears " +
        "SpotifyEpisodesQueryIsExpensive because ascending order can flip back.")]
    public async Task non_expensive_query_clears_podcast_flag()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        podcast.SpotifyEpisodesQueryIsExpensive = true;
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            podcast,
            DomainTestFixture.UtcDaysAgo(5),
            _fixture.CreateDuration(),
            _fixture.CreateTitle());
        EpisodeServicePresence.SetSpotifyIdentity(episode, null);
        EpisodeServicePresence.Upsert(episode, ServiceKeys.Spotify, null, null);
        var sut = CreateEnricher(isExpensiveQuery: false);

        // Act
        await sut.Enrich(
            new EnrichmentRequest(podcast, [episode], episode),
            new IndexingContext(),
            new EnrichmentContext());

        // Assert
        podcast.SpotifyEpisodesQueryIsExpensive.Should().BeFalse();
    }

    [Fact(DisplayName =
        "When Spotify FindEpisode returns an inconclusive order probe, the side-effect leaves " +
        "SpotifyEpisodesQueryIsExpensive unchanged because a thin sample must not invent order.")]
    public async Task inconclusive_query_leaves_podcast_flag()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        podcast.SpotifyEpisodesQueryIsExpensive = true;
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(
            podcast,
            DomainTestFixture.UtcDaysAgo(5),
            _fixture.CreateDuration(),
            _fixture.CreateTitle());
        EpisodeServicePresence.SetSpotifyIdentity(episode, null);
        EpisodeServicePresence.Upsert(episode, ServiceKeys.Spotify, null, null);
        var sut = CreateEnricher(isExpensiveQuery: null);

        // Act
        await sut.Enrich(
            new EnrichmentRequest(podcast, [episode], episode),
            new IndexingContext(),
            new EnrichmentContext());

        // Assert
        podcast.SpotifyEpisodesQueryIsExpensive.Should().BeTrue();
    }

    private SpotifyEpisodeEnricher CreateEnricher(bool? isExpensiveQuery) =>
        new(
            new ExpensiveQueryOnlySpotifyEpisodeResolver(isExpensiveQuery),
            EpisodeDomainTestServices.CreatePlatformMatcher(),
            new SpotifyEpisodeAdapter(),
            EpisodeDomainTestServices.CreateEnrichmentApplicator(),
            new SpotifyExpensiveQuerySideEffect(NullLogger<SpotifyExpensiveQuerySideEffect>.Instance),
            new HtmlSanitiser(NullLogger<HtmlSanitiser>.Instance),
            new CatalogueLookupMisses(),
            NullLogger<SpotifyEpisodeEnricher>.Instance);

    private sealed class ExpensiveQueryOnlySpotifyEpisodeResolver(bool? isExpensiveQuery) : ISpotifyEpisodeResolver
    {
        public Task<FindEpisodeResponse> FindEpisode(
            FindSpotifyEpisodeRequest request,
            IndexingContext indexingContext,
            Func<SimpleEpisode, bool>? reducer = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new FindEpisodeResponse(FullEpisode: null, IsExpensiveQuery: isExpensiveQuery));
    }
}
