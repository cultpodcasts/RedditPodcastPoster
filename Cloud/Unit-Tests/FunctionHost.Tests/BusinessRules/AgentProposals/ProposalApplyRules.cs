using System.Net;
using System.Text.Json;
using Api.Handlers;
using Api.Handlers.Proposals;
using Api.Services.Episodes;
using Api.Services.Proposals;
using AutoFixture;
using FluentAssertions;
using FunctionHost.Tests.Api;
using FunctionHost.Tests.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;
using Episode = RedditPodcastPoster.Models.Episodes.Episode;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace FunctionHost.Tests.BusinessRules.AgentProposals;

/// <summary>Applying an approved episode edit proposal for an approver without curate (cultpodcasts/Api#603).</summary>
public class ProposalApplyRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Podcast _podcast;
    private readonly Episode _episode;
    private readonly Guid _proposalId;
    private readonly string _approver;
    private readonly string _submitter;
    private readonly string _newTitle;
    private ClaimedProposal _proposal;
    private ProposalReadResult? _read;
    private Episode? _written;

    public ProposalApplyRules()
    {
        _podcast = _fixture.CreatePodcast();
        _episode = _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.Title = _fixture.CreateTitle();
            e.Description = _fixture.Create<string>();
            e.SearchTerms = null;
            e.Subjects = [_fixture.Create<string>(), _fixture.Create<string>()];
            e.ReleaseUtc = DomainTestFixture.UtcAtTime(-60, _fixture.CreateNonMidnightTimeOfDay());
        });
        _proposalId = _fixture.Create<Guid>();
        _approver = _fixture.Create<string>();
        _submitter = _fixture.Create<string>();
        _newTitle = _fixture.CreateTitle();
        _proposal = Proposal(Change("title", _episode.Title, _newTitle));

        _mocker.GetMock<IProposalReader>()
            .Setup(x => x.Read(_proposalId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _read ?? new ProposalReadResult(ProposalReadStatus.Found, _proposal));
        _mocker.GetMock<IPodcastRepository>().Setup(x => x.GetPodcast(_podcast.Id)).ReturnsAsync(_podcast);
        var episodes = _mocker.GetMock<IEpisodeRepository>();
        episodes.Setup(x => x.GetEpisodeWithETag(_podcast.Id, _episode.Id))
            .ReturnsAsync(() => new ETagged<Episode>(_episode, _fixture.Create<string>()));
        episodes.Setup(x => x.TryReplace(It.IsAny<Episode>(), It.IsAny<string>()))
            .Callback<Episode, string>((episode, _) => _written = episode)
            .ReturnsAsync(true);
        _mocker.GetMock<IEpisodeSearchIndexerService>()
            .Setup(x => x.IndexEpisode(It.IsAny<Podcast>(), It.IsAny<Episode>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntitySearchIndexerResponse { IndexerState = IndexerState.Executed });
        _mocker.Use(new EpisodeChangeApplier(NullLogger<EpisodeChangeApplier>.Instance));
        _mocker.Use(new SearchCleanupMock().Cleanup);
        _mocker.Use<IEpisodeUpdateService>(_mocker.CreateInstance<EpisodeUpdateService>());
    }

    [Fact(DisplayName = "An approved proposal is written through the conditional episode update and answered 202 with " +
                        "no body.")]
    public async Task approved_change_is_written_and_acknowledged()
    {
        // Act
        var (status, body) = await Apply("supervise");

        // Assert
        status.Should().Be(HttpStatusCode.Accepted);
        body.Should().BeNull();
        _written!.Title.Should().Be(_newTitle);
        _mocker.GetMock<IEpisodeSearchIndexerService>().Verify(
            x => x.IndexEpisode(_podcast, _episode, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "Only the named fields are written, each with its after value; search terms of \"\" clear them.")]
    public async Task only_the_named_fields_are_written()
    {
        // Arrange
        _episode.SearchTerms = _fixture.Create<string>();
        var title = _episode.Title;
        var subjects = _episode.Subjects.ToList();
        var description = _fixture.Create<string>();
        _proposal = Proposal(
            Change("description", _episode.Description, description),
            Change("searchTerms", _episode.SearchTerms, ""),
            Change("ignored", false, true));

        // Act
        var (status, _) = await Apply("supervise");

        // Assert
        status.Should().Be(HttpStatusCode.Accepted);
        _written!.Description.Should().Be(description);
        _written.SearchTerms.Should().BeNullOrEmpty();
        _written.Ignored.Should().BeTrue();
        _written.Title.Should().Be(title);
        _written.Subjects.Should().Equal(subjects);
        _written.Removed.Should().BeFalse();
    }

    [Fact(DisplayName = "Proposed subjects and removal are written.")]
    public async Task subjects_and_removal_are_written()
    {
        // Arrange
        var added = _fixture.Create<string>();
        _proposal = Proposal(
            Change("subjects", _episode.Subjects.ToArray(), new[] { added }),
            Change("removed", false, true));

        // Act
        var (status, _) = await Apply("admin");

        // Assert
        status.Should().Be(HttpStatusCode.Accepted);
        _written!.Subjects.Should().Equal(added);
        _written.Removed.Should().BeTrue();
    }

    [Theory(DisplayName = "An approver is an admin or a supervise holder who is a person and not curate:supervised; " +
                          "anyone else is refused 403 and the proposal is not read.")]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "curate" }, false)]
    [InlineData(new[] { "supervise", "curate:supervised" }, false)]
    [InlineData(new[] { "admin", "curate:supervised" }, false)]
    [InlineData(new[] { "supervise" }, true)]
    [InlineData(new[] { "admin" }, true)]
    public async Task ineligible_callers_are_refused_before_reading(string[] permissions, bool machine)
    {
        // Act
        var (status, _) = await Apply(machine, _approver, permissions);

        // Assert
        status.Should().Be(HttpStatusCode.Forbidden);
        _written.Should().BeNull();
        _mocker.GetMock<IProposalReader>().Verify(
            x => x.Read(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory(DisplayName = "A proposal claimed by another person is refused 403, even to an admin.")]
    [InlineData("supervise")]
    [InlineData("admin")]
    public async Task claim_of_another_is_refused(string permission)
    {
        // Arrange
        _proposal = _proposal with { ClaimedBy = _fixture.Create<string>() };

        // Act
        var (status, _) = await Apply(permission);

        // Assert
        status.Should().Be(HttpStatusCode.Forbidden);
        _written.Should().BeNull();
    }

    [Fact(DisplayName = "A supervisor never approves their own proposal; an admin may.")]
    public async Task own_proposal_needs_admin()
    {
        // Arrange
        _proposal = _proposal with { Submitter = _approver };

        // Act
        var (supervisor, _) = await Apply("supervise");
        var writtenBySupervisor = _written;
        var (admin, _) = await Apply("admin");

        // Assert
        supervisor.Should().Be(HttpStatusCode.Forbidden);
        writtenBySupervisor.Should().BeNull();
        admin.Should().Be(HttpStatusCode.Accepted);
    }

    [Theory(DisplayName = "When the submitter's supervisors are named, only they or an admin may approve.")]
    [InlineData("supervise", true, HttpStatusCode.Accepted)]
    [InlineData("supervise", false, HttpStatusCode.Forbidden)]
    [InlineData("admin", false, HttpStatusCode.Accepted)]
    public async Task named_supervisors_are_applied(string permission, bool named, HttpStatusCode expected)
    {
        // Arrange
        _proposal = _proposal with { Supervisors = [named ? _approver : _fixture.Create<string>()] };

        // Act
        var (status, _) = await Apply(permission);

        // Assert
        status.Should().Be(expected);
    }

    [Theory(DisplayName = "A proposal that is not for an episode, names no field, names a field twice or one not " +
                          "allowed, or holds a value of the wrong type or over its limit is refused 400 and nothing is " +
                          "written.")]
    [InlineData("type")]
    [InlineData("empty")]
    [InlineData("missing")]
    [InlineData("null-change")]
    [InlineData("field")]
    [InlineData("twice")]
    [InlineData("before-type")]
    [InlineData("after-type")]
    [InlineData("subjects-type")]
    [InlineData("blank-title")]
    [InlineData("long-title")]
    [InlineData("long-description")]
    [InlineData("long-search-terms")]
    [InlineData("many-subjects")]
    [InlineData("long-subject")]
    public async Task invalid_proposals_are_refused(string fault)
    {
        // Arrange
        var title = Change("title", _episode.Title, _newTitle);
        var subjects = _episode.Subjects.ToArray();
        _proposal = fault switch
        {
            "type" => _proposal with { Type = _fixture.Create<string>() },
            "empty" => Proposal(),
            "missing" => _proposal with { Changes = null },
            "null-change" => _proposal with { Changes = [null] },
            "field" => Proposal(Change("posted", false, true)),
            "twice" => Proposal(title, title),
            "before-type" => Proposal(Change("ignored", _fixture.Create<string>(), true)),
            "after-type" => Proposal(Change("removed", false, _fixture.Create<string>())),
            "subjects-type" => Proposal(Change("subjects", subjects, new[] { _fixture.Create<int>() })),
            "blank-title" => Proposal(Change("title", _episode.Title, "  ")),
            "long-title" => Proposal(Change("title", _episode.Title, Text(501))),
            "long-description" => Proposal(Change("description", _episode.Description, Text(10_001))),
            "long-search-terms" => Proposal(Change("searchTerms", "", Text(1001))),
            "many-subjects" => Proposal(Change("subjects", subjects, Enumerable.Range(0, 31).Select(_ => _fixture.Create<string>()).ToArray())),
            _ => Proposal(Change("subjects", subjects, new[] { Text(101) }))
        };

        // Act
        var (status, _) = await Apply("admin");

        // Assert
        status.Should().Be(HttpStatusCode.BadRequest);
        _written.Should().BeNull();
    }

    [Theory(DisplayName = "When a named field no longer holds its before value, the answer is 409 stale with the " +
                          "named fields as they are now, and nothing is written.")]
    [InlineData("title")]
    [InlineData("description")]
    [InlineData("searchTerms")]
    [InlineData("subjects")]
    [InlineData("subjects-order")]
    [InlineData("ignored")]
    [InlineData("removed")]
    public async Task moved_field_is_stale(string moved)
    {
        // Arrange
        var field = moved == "subjects-order" ? "subjects" : moved;
        _proposal = Proposal(field switch
        {
            "title" or "description" => Change(field, _fixture.Create<string>(), _newTitle),
            "searchTerms" => Change(field, _fixture.Create<string>(), _newTitle),
            "subjects" => Change(field,
                moved == "subjects-order" ? _episode.Subjects.AsEnumerable().Reverse().ToArray() : [],
                new[] { _newTitle }),
            _ => Change(field, true, false)
        });

        // Act
        var (status, body) = await Apply("supervise");

        // Assert
        status.Should().Be(HttpStatusCode.Conflict);
        body!.Value.GetProperty("status").GetString().Should().Be("stale");
        body.Value.GetProperty("current").EnumerateObject().Select(x => x.Name).Should().Equal(field);
        _written.Should().BeNull();
    }

    [Fact(DisplayName = "Null search terms and null subjects read as \"\" and [], as the proposal read answers them.")]
    public async Task null_values_read_as_empty()
    {
        // Arrange
        _episode.SearchTerms = null;
        _episode.Subjects = null!;
        _proposal = Proposal(
            Change("searchTerms", "", _fixture.Create<string>()),
            Change("subjects", Array.Empty<string>(), new[] { _fixture.Create<string>() }));

        // Act
        var (status, _) = await Apply("admin");

        // Assert
        status.Should().Be(HttpStatusCode.Accepted);
    }

    [Fact(DisplayName = "When another edit lands between the read and the write, the episode is read and checked " +
                        "again, and a moved field is then stale.")]
    public async Task edit_during_apply_is_checked_again()
    {
        // Arrange
        var other = _fixture.CreateTitle();
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(x => x.TryReplace(It.IsAny<Episode>(), It.IsAny<string>()))
            .Callback(() => _episode.Title = other)
            .ReturnsAsync(false);

        // Act
        var (status, body) = await Apply("supervise");

        // Assert
        status.Should().Be(HttpStatusCode.Conflict);
        body!.Value.GetProperty("current").GetProperty("title").GetString().Should().Be(other);
    }

    [Fact(DisplayName = "An episode that keeps changing is answered 409 without a status: nothing was written.")]
    public async Task repeatedly_lost_write_waits_again()
    {
        // Arrange
        _proposal = Proposal(Change("ignored", false, true));
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(x => x.TryReplace(It.IsAny<Episode>(), It.IsAny<string>()))
            .Callback(() => _episode.Ignored = false)
            .ReturnsAsync(false);

        // Act
        var (status, body) = await Apply("supervise");

        // Assert
        AssertNothingWritten(status, body);
    }

    [Theory(DisplayName = "A proposal of no approval in progress is 404; one that cannot be read for any other reason " +
                          "is 409 without a status.")]
    [InlineData(ProposalReadStatus.NotFound, HttpStatusCode.NotFound)]
    [InlineData(ProposalReadStatus.Unreadable, HttpStatusCode.Conflict)]
    public async Task unread_proposal_writes_nothing(ProposalReadStatus read, HttpStatusCode expected)
    {
        // Arrange
        _read = new ProposalReadResult(read);

        // Act
        var (status, body) = await Apply("admin");

        // Assert
        status.Should().Be(expected);
        body!.Value.TryGetProperty("status", out _).Should().BeFalse();
        _written.Should().BeNull();
    }

    [Theory(DisplayName = "A podcast or episode that does not exist under the proposal's podcast id is 404.")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task missing_item_is_not_found(bool podcastMissing)
    {
        // Arrange
        _proposal = podcastMissing
            ? _proposal with { PodcastId = _fixture.Create<Guid>() }
            : _proposal with { EpisodeId = _fixture.Create<Guid>() };

        // Act
        var (status, _) = await Apply("admin");

        // Assert
        status.Should().Be(HttpStatusCode.NotFound);
        _written.Should().BeNull();
    }

    [Theory(DisplayName = "When the podcast or episode cannot be read, the answer is 409 without a status.")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task failed_read_writes_nothing(bool podcastFails)
    {
        // Arrange
        var failure = new InvalidOperationException(_fixture.Create<string>());
        if (podcastFails)
        {
            _mocker.GetMock<IPodcastRepository>().Setup(x => x.GetPodcast(_podcast.Id)).ThrowsAsync(failure);
        }
        else
        {
            _mocker.GetMock<IEpisodeRepository>()
                .Setup(x => x.GetEpisodeWithETag(_podcast.Id, _episode.Id)).ThrowsAsync(failure);
        }

        // Act
        var (status, body) = await Apply("admin");

        // Assert
        AssertNothingWritten(status, body);
    }

    [Fact(DisplayName = "An update the episode PATCH would refuse is answered 422 and nothing is written.")]
    public async Task refused_update_is_unprocessable()
    {
        // Arrange
        _episode.ApprovalStatus = ApprovalStatus.AwaitingApproval;
        _proposal = Proposal(Change("removed", _episode.IsRemoved(), false));

        // Act
        var (status, _) = await Apply("admin");

        // Assert
        status.Should().Be(HttpStatusCode.UnprocessableEntity);
        _written.Should().BeNull();
    }

    [Fact(DisplayName = "When the write itself fails the outcome is unknown: the request fails and is not answered " +
                        "as written or as not written.")]
    public async Task failed_write_is_unknown()
    {
        // Arrange
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(x => x.TryReplace(It.IsAny<Episode>(), It.IsAny<string>()))
            .ThrowsAsync(new InvalidOperationException(_fixture.Create<string>()));

        // Act
        var act = () => Apply("admin");

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    private static void AssertNothingWritten(HttpStatusCode status, JsonElement? body)
    {
        status.Should().Be(HttpStatusCode.Conflict);
        body!.Value.TryGetProperty("status", out _).Should().BeFalse();
    }

    private string Text(int length) => string.Concat(Enumerable.Range(0, length / 32 + 1)
        .Select(_ => _fixture.Create<Guid>().ToString("N")))[..length];

    private static ProposedChange Change(string field, object before, object after) => new()
    {
        Field = field,
        Before = JsonSerializer.SerializeToElement(before),
        After = JsonSerializer.SerializeToElement(after)
    };

    private ClaimedProposal Proposal(params ProposedChange[] changes) => new()
    {
        Id = _proposalId,
        Type = "episode",
        PodcastId = _podcast.Id,
        EpisodeId = _episode.Id,
        Changes = changes,
        Submitter = _submitter,
        Supervisors = null,
        ClaimedBy = _approver
    };

    private Task<(HttpStatusCode Status, JsonElement? Body)> Apply(string permission) =>
        Apply(false, _approver, [permission]);

    private async Task<(HttpStatusCode Status, JsonElement? Body)> Apply(
        bool machine, string subject, string[] permissions)
    {
        var claims = permissions.Select(x => new ClientPrincipalClaim { Type = "permissions", Value = x })
            .Append(new ClientPrincipalClaim { Type = System.Security.Claims.ClaimTypes.NameIdentifier, Value = subject });
        if (machine)
        {
            claims = claims.Append(new ClientPrincipalClaim { Type = "gty", Value = "client-credentials" });
        }

        var handler = _mocker.CreateInstance<PostProposalApplyHandler>();
        var (request, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var response = await handler.Handle(
            new HandlerContext(request.Object, new ClientPrincipal { Claims = claims.ToArray() }),
            _proposalId,
            CancellationToken.None);
        if (response.Body.Length == 0)
        {
            return (response.StatusCode, null);
        }

        response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(response.Body);
        return (response.StatusCode, body.RootElement.Clone());
    }
}
