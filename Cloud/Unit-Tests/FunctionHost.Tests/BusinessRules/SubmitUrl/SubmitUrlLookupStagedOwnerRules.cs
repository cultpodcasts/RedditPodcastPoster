using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using Api.Handlers;
using Api.Handlers.SubmitUrl;
using Api.Services.SubmitUrl;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;
using FunctionHost.Tests.Api;

namespace FunctionHost.Tests.BusinessRules.SubmitUrl;

/// <summary>
/// Submit lookup <c>staged</c> and <c>owner</c> fields (#1813 PR B, #1851). Drives the real handler and the real
/// annotator end to end (JSON body), with the repository, router and membership lookup mocked.
/// </summary>
public class SubmitUrlLookupStagedOwnerRules
{
    private const string OwnerSubject = "auth0|owner";
    private const string OtherSubject = "auth0|other";

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    private static async IAsyncEnumerable<T> AsyncItems<T>(params T[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }

        await Task.CompletedTask;
    }

    private static async Task<JsonElement> BodyOf(HttpResponseData response)
    {
        response.Body.Position = 0;
        using var reader = new StreamReader(response.Body, leaveOpen: true);
        using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
        return doc.RootElement.Clone();
    }

    private async Task<(HttpResponseData Response, JsonElement Body)> Lookup(
        Uri url,
        UrlMembershipLookupResult membership,
        bool flagOn,
        string? subject,
        params string[] scopes)
    {
        _mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = flagOn }));
        _mocker.GetMock<ISubmitUrlLookupService>()
            .Setup(s => s.LookupAsync(url, It.IsAny<CancellationToken>()))
            .ReturnsAsync(membership);
        _mocker.Use<ISubmitUrlLookupAnnotator>(_mocker.CreateInstance<SubmitUrlLookupAnnotator>());
        var handler = _mocker.CreateInstance<GetSubmitUrlLookupHandler>();
        var claims = scopes.Select(s => new ClientPrincipalClaim { Type = "permissions", Value = s }).ToList();
        if (subject != null)
        {
            claims.Add(new ClientPrincipalClaim { Type = ClaimTypes.NameIdentifier, Value = subject });
        }

        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");
        var response = await handler.Handle(
            new HandlerContext(req.Object, new ClientPrincipal { Claims = claims }),
            url,
            CancellationToken.None);
        return (response, await BodyOf(response));
    }

    private StagedSubmission StagedBy(string subject, ContentKind kind = ContentKind.Episode) => new()
    {
        Id = _fixture.CreateGuid(),
        State = StagedSubmissionState.Staged,
        SubmittedUrl = new Uri("https://open.spotify.com/episode/x"),
        Submitter = new StagedSubmissionSubmitter { Subject = subject, Permission = "submit" },
        Guess = new StagedSubmissionGuess { Kind = kind, Confidence = StagedSubmissionConfidence.Medium }
    };

    private void ActiveItems(params StagedSubmission[] items) =>
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(r => r.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncItems(items));

    private void RouteTo(EpisodeUrlRoute route) =>
        _mocker.GetMock<IEpisodeUrlRouter>()
            .Setup(r => r.RouteByOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync(route);

    private static UrlMembershipLookupResult Unknown() =>
        new(false, UrlMembershipLookupKinds.PodcastService);

    [Fact(DisplayName =
        "With the flag on, an active staged item shows as staged { id, kind } to its own submitter, with kind from the guess.")]
    public async Task staged_is_shown_to_its_own_submitter()
    {
        // Arrange
        var url = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId());
        var item = StagedBy(OwnerSubject, ContentKind.Film);
        ActiveItems(item);
        RouteTo(new EpisodeUrlRoute(null, null, null));

        // Act
        var (_, body) = await Lookup(url, Unknown(), true, OwnerSubject, "submit");

        // Assert
        body.GetProperty("staged").GetProperty("id").GetGuid().Should().Be(item.Id);
        body.GetProperty("staged").GetProperty("kind").GetString().Should().Be("Film");
    }

    [Fact(DisplayName =
        "With the flag on, a curator (curate or curate:supervised) sees another submitter's active staged item.")]
    public async Task staged_is_shown_to_a_curator()
    {
        // Arrange
        var url = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId());
        var item = StagedBy(OwnerSubject);
        ActiveItems(item);
        RouteTo(new EpisodeUrlRoute(null, null, null));

        // Act
        var (_, curate) = await Lookup(url, Unknown(), true, OtherSubject, "curate");

        // Assert
        ActiveItems(item);
        var (_, supervised) = await Lookup(url, Unknown(), true, OtherSubject, "curate:supervised");

        curate.GetProperty("staged").GetProperty("id").GetGuid().Should().Be(item.Id);
        supervised.GetProperty("staged").GetProperty("id").GetGuid().Should().Be(item.Id);
    }

    [Fact(DisplayName =
        "With the flag on, a submit-only caller never sees another submitter's staged item: staged is omitted (parity with GET staged, which is 404).")]
    public async Task staged_is_omitted_for_another_submitter()
    {
        // Arrange
        var url = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId());
        ActiveItems(StagedBy(OwnerSubject));
        RouteTo(new EpisodeUrlRoute(null, null, null));

        // Act
        var (_, body) = await Lookup(url, Unknown(), true, OtherSubject, "submit");

        // Assert
        body.TryGetProperty("staged", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "With the flag on, a submit-only caller with no subject sees no staged item, even though the item's submitter subject could be blank.")]
    public async Task staged_is_omitted_for_a_blank_subject()
    {
        // Arrange
        var url = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId());
        ActiveItems(StagedBy(string.Empty));
        RouteTo(new EpisodeUrlRoute(null, null, null));

        // Act
        var (_, body) = await Lookup(url, Unknown(), true, null, "submit");

        // Assert
        body.TryGetProperty("staged", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "With the flag on and no active staged item for the URL, staged is omitted.")]
    public async Task staged_is_omitted_when_none_exists()
    {
        // Arrange
        var url = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId());
        ActiveItems();
        RouteTo(new EpisodeUrlRoute(null, null, null));

        // Act
        var (_, body) = await Lookup(url, Unknown(), true, OwnerSubject, "curate");

        // Assert
        body.TryGetProperty("staged", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "The staged lookup finds the item by the normalised URL (StagedSubmissionUrlNormaliser), the key a staged item is stored under.")]
    public async Task staged_is_looked_up_by_the_normalised_url()
    {
        // Arrange
        var id = _fixture.CreateYouTubeId();
        var url = new Uri($"https://www.YouTube.com/watch?v={id}&si=tracking");
        ActiveItems();
        RouteTo(new EpisodeUrlRoute(null, null, null));

        // Act
        await Lookup(url, Unknown(), true, OwnerSubject, "curate");

        // Assert
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(
            r => r.GetActiveByNormalisedUrl(
                StagedSubmissionUrlNormaliser.Normalise(url), It.IsAny<CancellationToken>()),
            Times.Once);
        StagedSubmissionUrlNormaliser.Normalise(url).Should().Be($"https://www.youtube.com/watch?v={id}");
    }

    [Fact(DisplayName =
        "With the flag off the lookup is unchanged: no staged and no owner, and neither the staged repository nor the owner router is called.")]
    public async Task flag_off_lookup_is_unchanged_and_uses_no_new_dependency()
    {
        // Arrange
        var url = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId());

        // Act
        var (response, body) = await Lookup(url, Unknown(), false, OwnerSubject, "curate");

        // Assert
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        body.TryGetProperty("staged", out _).Should().BeFalse();
        body.TryGetProperty("owner", out _).Should().BeFalse();
        body.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("known", "kind");
        _mocker.GetMock<IStagedSubmissionRepository>().VerifyNoOtherCalls();
        _mocker.GetMock<IEpisodeUrlRouter>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "With the flag on, an unknown YouTube link no podcast or parent claims shows owner { title, ids } with the channel id and channel title.")]
    public async Task owner_is_shown_for_an_unclaimed_youtube_link()
    {
        // Arrange
        var url = _fixture.DefaultYouTubeUrl(_fixture.CreateYouTubeId());
        var channelId = _fixture.CreateYouTubeChannelId();
        const string title = "A Channel Title";
        ActiveItems();
        RouteTo(new EpisodeUrlRoute(
            new EpisodeUrlOwner(null, new EpisodeUrlOwnerIds(YouTubeChannelId: channelId, YouTubeChannelTitle: title)),
            null,
            null));

        // Act
        var (_, body) = await Lookup(url, Unknown(), true, OwnerSubject, "curate");

        // Assert
        var owner = body.GetProperty("owner");
        owner.GetProperty("title").GetString().Should().Be(title);
        owner.GetProperty("ids").GetProperty("youTubeChannelId").GetString().Should().Be(channelId);
        owner.GetProperty("ids").TryGetProperty("spotifyShowId", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "With the flag on, an unknown Spotify or Apple link no podcast or parent claims shows the show ids and a null title (only YouTube channel titles are derived).")]
    public async Task owner_title_is_null_for_spotify_and_apple()
    {
        // Arrange
        var spotifyShow = _fixture.CreateSpotifyId();
        var appleShow = _fixture.CreateAppleId();
        ActiveItems();
        RouteTo(new EpisodeUrlRoute(
            new EpisodeUrlOwner(null, new EpisodeUrlOwnerIds(SpotifyShowId: spotifyShow, ApplePodcastId: appleShow)),
            null,
            null));

        // Act
        var (_, body) = await Lookup(
            _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId()), Unknown(), true, OwnerSubject, "curate");

        // Assert
        var owner = body.GetProperty("owner");
        owner.GetProperty("title").ValueKind.Should().Be(JsonValueKind.Null);
        owner.GetProperty("ids").GetProperty("spotifyShowId").GetString().Should().Be(spotifyShow);
        owner.GetProperty("ids").GetProperty("applePodcastId").GetInt64().Should().Be(appleShow);
    }

    [Fact(DisplayName =
        "A link a podcast owns gets no owner: the owner is only for links no podcast or parent claims.")]
    public async Task owner_is_omitted_when_a_podcast_owns_the_link()
    {
        // Arrange
        var url = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId());
        ActiveItems();
        RouteTo(new EpisodeUrlRoute(
            new EpisodeUrlOwner(null, new EpisodeUrlOwnerIds(SpotifyShowId: _fixture.CreateSpotifyId())),
            _fixture.CreatePodcast(),
            null));

        // Act
        var (_, body) = await Lookup(url, Unknown(), true, OwnerSubject, "curate");

        // Assert
        body.TryGetProperty("owner", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "A link a news organisation or TV show owns gets no owner: the owner is only for links no podcast or parent claims.")]
    public async Task owner_is_omitted_when_a_parent_owns_the_link()
    {
        // Arrange
        var url = _fixture.DefaultYouTubeUrl(_fixture.CreateYouTubeId());
        ActiveItems();
        RouteTo(new EpisodeUrlRoute(
            new EpisodeUrlOwner(null, new EpisodeUrlOwnerIds(YouTubeChannelId: _fixture.CreateYouTubeChannelId())),
            null,
            CatalogueParentMatch.For(new TvShow { Id = _fixture.CreateGuid(), Name = _fixture.CreateTitle() })));

        // Act
        var (_, body) = await Lookup(url, Unknown(), true, OwnerSubject, "curate");

        // Assert
        body.TryGetProperty("owner", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "A rejected link (BBC News page) gets neither staged nor owner, and neither the staged repository nor the owner router is called.")]
    public async Task rejected_link_omits_staged_and_owner()
    {
        // Arrange
        var url = new Uri($"https://www.bbc.com/news/{_fixture.CreateGuid():N}");
        var rejected = new UrlMembershipLookupResult(
            false, UrlMembershipLookupKinds.Unrecognised, Rejected: true, RejectionMessage: "rejected");

        // Act
        var (_, body) = await Lookup(url, rejected, true, OwnerSubject, "curate");

        // Assert
        body.TryGetProperty("staged", out _).Should().BeFalse();
        body.TryGetProperty("owner", out _).Should().BeFalse();
        _mocker.GetMock<IStagedSubmissionRepository>().VerifyNoOtherCalls();
        _mocker.GetMock<IEpisodeUrlRouter>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "A known link (an episode already in the catalogue) gets no owner and the owner lookup is not run.")]
    public async Task owner_is_omitted_for_a_known_link()
    {
        // Arrange
        var url = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId());
        ActiveItems();

        // Act
        var (_, body) = await Lookup(
            url,
            new UrlMembershipLookupResult(true, UrlMembershipLookupKinds.PodcastService, PodcastId: _fixture.CreateGuid()),
            true,
            OwnerSubject,
            "curate");

        // Assert
        body.TryGetProperty("owner", out _).Should().BeFalse();
        _mocker.GetMock<IEpisodeUrlRouter>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "An ambiguous link (episode held by several podcasts) gets no owner and the owner lookup is not run.")]
    public async Task owner_is_omitted_for_an_ambiguous_link()
    {
        // Arrange
        var url = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId());
        ActiveItems();

        // Act
        var (_, body) = await Lookup(
            url,
            new UrlMembershipLookupResult(
                false, UrlMembershipLookupKinds.PodcastService, Ambiguous: true,
                PodcastIds: [_fixture.CreateGuid(), _fixture.CreateGuid()]),
            true,
            OwnerSubject,
            "curate");

        // Assert
        body.TryGetProperty("owner", out _).Should().BeFalse();
        _mocker.GetMock<IEpisodeUrlRouter>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "A streaming link (not a Spotify, Apple or YouTube podcast-platform link) gets no owner and the owner lookup is not run.")]
    public async Task owner_is_omitted_for_a_non_platform_link()
    {
        // Arrange
        var url = new Uri($"https://www.bbc.co.uk/sounds/play/{_fixture.CreateYouTubeId()}");
        ActiveItems();

        // Act
        var (_, body) = await Lookup(
            url, new UrlMembershipLookupResult(false, UrlMembershipLookupKinds.Streaming, Service: "bbcSounds"),
            true, OwnerSubject, "curate");

        // Assert
        body.TryGetProperty("owner", out _).Should().BeFalse();
        _mocker.GetMock<IEpisodeUrlRouter>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "When the owner lookup yields no ids, owner is omitted rather than shown empty.")]
    public async Task owner_is_omitted_when_no_ids_are_found()
    {
        // Arrange
        var url = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId());
        ActiveItems();
        RouteTo(new EpisodeUrlRoute(new EpisodeUrlOwner(null, EpisodeUrlOwnerIds.None), null, null));

        // Act
        var (_, body) = await Lookup(url, Unknown(), true, OwnerSubject, "curate");

        // Assert
        body.TryGetProperty("owner", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "When the owner lookup throws (provider API failure), owner is omitted, the lookup still answers 200 with its normal fields, and a Warning with the stable prefix SubmitLookupOwnerFailed: is logged.")]
    public async Task owner_lookup_failure_omits_owner_and_lookup_still_200()
    {
        // Arrange
        var url = _fixture.DefaultYouTubeUrl(_fixture.CreateYouTubeId());
        ActiveItems(StagedBy(OwnerSubject));
        _mocker.GetMock<IEpisodeUrlRouter>()
            .Setup(r => r.RouteByOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()))
            .ThrowsAsync(new InvalidOperationException("YouTube quota"));

        // Act
        var (response, body) = await Lookup(url, Unknown(), true, OwnerSubject, "submit");

        // Assert
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        body.TryGetProperty("owner", out _).Should().BeFalse();
        body.GetProperty("known").GetBoolean().Should().BeFalse();
        body.TryGetProperty("staged", out _).Should().BeTrue();
        _mocker.GetMock<ILogger<SubmitUrlLookupAnnotator>>().Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => $"{v}".StartsWith("SubmitLookupOwnerFailed:")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "The owner ids come only from the server-side router, never from the request: the owner lookup is given the looked-up URL and nothing a client sends.")]
    public async Task owner_ids_are_server_derived_from_the_url()
    {
        // Arrange
        var url = _fixture.DefaultYouTubeUrl(_fixture.CreateYouTubeId());
        ActiveItems();
        RouteTo(new EpisodeUrlRoute(null, null, null));

        // Act
        await Lookup(url, Unknown(), true, OwnerSubject, "curate");

        // Assert
        _mocker.GetMock<IEpisodeUrlRouter>().Verify(
            r => r.RouteByOwner(url, It.IsAny<IndexingContext>()), Times.Once);
    }

    [Fact(DisplayName =
        "The lookup is a query: it writes nothing to the staged repository (CQRS).")]
    public async Task lookup_changes_no_state()
    {
        // Arrange
        var url = _fixture.DefaultSpotifyUrl(_fixture.CreateSpotifyId());
        ActiveItems(StagedBy(OwnerSubject));
        RouteTo(new EpisodeUrlRoute(null, null, null));

        // Act
        await Lookup(url, Unknown(), true, OwnerSubject, "curate");

        // Assert
        _mocker.GetMock<IStagedSubmissionRepository>().Verify(
            r => r.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IStagedSubmissionRepository>().VerifyNoOtherCalls();
    }
}
