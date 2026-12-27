using System.Net;
using Api.Dtos.Extensions;
using Api.Handlers;
using Api.Handlers.Discovery;
using Api.Models;
using Api.Services.Discovery;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Discovery;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Discovery;

/// <summary>#1703: the hold query read model and the command permission rules.</summary>
public class DiscoveryIdentityHoldHandlerRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "The holds query model carries the count of open holds as the tab badge, and each hold's video, candidates and preselection, because the website picker renders only from it.")]
    public void holds_query_model_has_count_and_candidates()
    {
        // Arrange
        var preselected = _fixture.CreateGuid();
        IReadOnlyList<DiscoveryIdentityHold> holds =
        [
            new DiscoveryIdentityHold
            {
                Id = _fixture.CreateGuid(),
                Title = _fixture.CreateTitle(),
                Candidates =
                [
                    new DiscoveryIdentityHoldCandidate { PodcastId = preselected, Name = "A" },
                    new DiscoveryIdentityHoldCandidate { PodcastId = _fixture.CreateGuid(), Name = "B" }
                ],
                PreselectedPodcastId = preselected
            },
            new DiscoveryIdentityHold { Id = _fixture.CreateGuid() }
        ];

        // Act
        var dto = holds.ToDto();

        // Assert
        dto.Count.Should().Be(2);
        dto.Holds.Should().HaveCount(2);
        dto.Holds[0].Candidates.Select(x => x.PodcastId).Should().Contain(preselected);
        dto.Holds[0].PreselectedPodcastId.Should().Be(preselected);
        dto.Holds[0].Title.Should().Be(holds[0].Title);
    }

    [Fact(DisplayName =
        "A caller who holds curate:supervised is refused the resolve with 403 and nothing is re-submitted, because resolving ingests and a supervised curator's discovery submit is held for a supervisor.")]
    public async Task supervised_curator_cannot_resolve()
    {
        // Arrange
        var context = _mocker.GetMock<IHandlerContext>();
        context.Setup(c => c.HasScope(DiscoveryPermissions.CurateSupervised)).Returns(true);
        context.Setup(c => c.Json(HttpStatusCode.Forbidden, It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Microsoft.Azure.Functions.Worker.Http.HttpResponseData)null!);
        var sut = _mocker.CreateInstance<PostDiscoveryIdentityHoldResolveHandler>();

        // Act
        await sut.Handle(context.Object,
            new DiscoveryIdentityHoldResolveRoute(_fixture.CreateGuid(), _fixture.CreateGuid()), CancellationToken.None);

        // Assert
        context.Verify(c => c.Json(HttpStatusCode.Forbidden, It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<IDiscoveryIdentityHoldService>().Verify(s => s.ResolveAsync(
            It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
