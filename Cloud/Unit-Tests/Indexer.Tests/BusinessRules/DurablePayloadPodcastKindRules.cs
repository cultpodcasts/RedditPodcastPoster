using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Indexer.Activities;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using Xunit;

namespace Indexer.Tests.BusinessRules;

/// <summary>
/// <see cref="IndexerContext"/> (alone and inside <see cref="IndexerContextWrapper"/>) is the only Durable payload
/// that carries a <see cref="PodcastBase"/>. These rules round-trip it with the serializer the host gives Durable.
/// </summary>
public class DurablePayloadPodcastKindRules
{
    private readonly DomainTestFixture _fixture = new();

    public static TheoryData<Type> PodcastKinds()
    {
        var data = new TheoryData<Type>();
        foreach (var type in typeof(PodcastBase).Assembly.GetTypes()
                     .Where(x => !x.IsAbstract && x.IsAssignableTo(typeof(PodcastBase))))
        {
            data.Add(type);
        }

        return data;
    }

    [Theory(DisplayName =
        "Every podcast kind in the recent episode candidates comes back from a Durable activity payload as the same " +
        "concrete type with all its members (#2323).")]
    [MemberData(nameof(PodcastKinds))]
    public void candidates_keep_their_concrete_podcast_kind(Type kind)
    {
        // Arrange
        var context = ContextWith(CreatePodcast(kind));

        // Act
        var read = RoundTrip(context);

        // Assert
        var podcast = read.RecentEpisodeCandidates!.Single().Podcast;
        podcast.Should().BeOfType(kind);
        // YouTubeIndexing is a computed view of the podcast itself, so it is a cycle to a member-by-member comparison.
        podcast.Should().BeEquivalentTo(
            context.RecentEpisodeCandidates!.Single().Podcast,
            options => options
                .PreferringRuntimeMemberTypes()
                .Excluding(x => x.YouTubeIndexing));
        read.RecentEpisodeCandidates!.Single().Episode.Id
            .Should().Be(context.RecentEpisodeCandidates!.Single().Episode.Id);
    }

    [Theory(DisplayName =
        "The Indexer pass input, which wraps the context, keeps every podcast kind's concrete type (#2323).")]
    [MemberData(nameof(PodcastKinds))]
    public void pass_input_keeps_concrete_podcast_kind(Type kind)
    {
        // Arrange
        var wrapper = new IndexerContextWrapper(ContextWith(CreatePodcast(kind)), 1, DateTime.UtcNow);

        // Act
        var read = RoundTrip(wrapper);

        // Assert
        read.IndexerContext.RecentEpisodeCandidates!.Single().Podcast.Should().BeOfType(kind);
    }

    [Fact(DisplayName =
        "A payload already in flight, written while the candidate's podcast was declared as Podcast and so carrying " +
        "only its own \"type\" member, reads back as a Podcast (#2323).")]
    public void in_flight_podcast_payload_reads_as_podcast()
    {
        // Arrange
        var podcast = (Podcast)CreatePodcast(typeof(Podcast));
        var payload = SerialiseToNode(ContextWith(podcast));
        var written = PodcastNode(payload);
        var declaredAsPodcast = SerialiseToNode(podcast).AsObject();

        // Act
        var read = Deserialise<IndexerContext>(payload.ToJsonString());

        // Assert
        JsonNode.DeepEquals(written, declaredAsPodcast).Should().BeTrue();
        read.RecentEpisodeCandidates!.Single().Podcast.Should().BeOfType<Podcast>()
            .Which.Name.Should().Be(podcast.Name);
    }

    [Fact(DisplayName = "A podcast payload with no \"type\" member reads as a Podcast (#2323).")]
    public void payload_without_kind_reads_as_podcast()
    {
        // Arrange
        var payload = SerialiseToNode(ContextWith(CreatePodcast(typeof(Podcast))));
        PodcastNode(payload).AsObject().Remove("type").Should().BeTrue();

        // Act
        var read = Deserialise<IndexerContext>(payload.ToJsonString());

        // Assert
        read.RecentEpisodeCandidates!.Single().Podcast.Should().BeOfType<Podcast>();
    }

    private PodcastBase CreatePodcast(Type kind)
    {
        var podcast = (PodcastBase)Activator.CreateInstance(kind)!;
        podcast.Id = _fixture.CreateGuid();
        podcast.Name = _fixture.CreateTitle();
        podcast.SpotifyId = _fixture.CreateSpotifyId();
        podcast.YouTubeChannelId = _fixture.CreateYouTubeChannelId();
        podcast.TitleRegex = _fixture.CreateTitle();
        if (podcast is NewsPodcast newsPodcast)
        {
            newsPodcast.NewsOrganisationId = _fixture.CreateGuid();
            newsPodcast.NewsOrganisationName = _fixture.CreateTitle();
        }

        return podcast;
    }

    private IndexerContext ContextWith(PodcastBase podcast) => new(
        RecentEpisodeCandidates:
        [new PodcastEpisode(podcast, new Episode { Id = _fixture.CreateGuid(), PodcastId = podcast.Id })]);

    private static JsonNode PodcastNode(JsonNode payload) =>
        Property(Property(payload, nameof(IndexerContext.RecentEpisodeCandidates))[0]!,
            nameof(PodcastEpisode.Podcast));

    private static JsonNode Property(JsonNode node, string name) =>
        node.AsObject().Single(x => string.Equals(x.Key, name, StringComparison.OrdinalIgnoreCase)).Value!;

    private static T RoundTrip<T>(T value) => Deserialise<T>(Serialise(value));

    private static JsonNode SerialiseToNode<T>(T value) => JsonNode.Parse(Serialise(value))!;

    private static string Serialise<T>(T value) =>
        HostSerialiser().Serialize(value, typeof(T), CancellationToken.None).ToString();

    private static T Deserialise<T>(string json) =>
        (T)HostSerialiser().Deserialize(
            new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)), typeof(T), CancellationToken.None)!;

    private static global::Azure.Core.Serialization.ObjectSerializer HostSerialiser()
    {
        var services = new ServiceCollection();
        services.AddFunctionsWorkerCore();
        Ioc.ConfigureServices(services);
        return services.BuildServiceProvider().GetRequiredService<IOptions<WorkerOptions>>().Value.Serializer!;
    }
}
