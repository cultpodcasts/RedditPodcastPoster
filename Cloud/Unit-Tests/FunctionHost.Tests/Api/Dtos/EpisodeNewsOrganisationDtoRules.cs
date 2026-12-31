using Api.Dtos.Extensions;
using Api.Dtos.Mapping;
using FluentAssertions;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;

namespace FunctionHost.Tests.Api.Dtos;

public class EpisodeNewsOrganisationDtoRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "The curator and public episode responses carry the episode's news organisation id and name, because " +
        "clients build the organisation's pages from them (ADR 0008).")]
    public async Task episode_dtos_carry_the_news_organisation()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        var organisationName = _fixture.CreateTitle();
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast, e =>
        {
            e.NewsOrganisationId = organisationId;
            e.NewsOrganisationName = organisationName;
        });
        var sut = _mocker.CreateInstance<EpisodeDtoMapper>();

        // Act
        var curator = await sut.ToDto(episode, podcast, []);
        var publicDto = episode.ToDto(podcast);

        // Assert
        curator.NewsOrganisationId.Should().Be(organisationId);
        curator.NewsOrganisationName.Should().Be(organisationName);
        publicDto.NewsOrganisationId.Should().Be(organisationId);
        publicDto.NewsOrganisationName.Should().Be(organisationName);
    }
}
