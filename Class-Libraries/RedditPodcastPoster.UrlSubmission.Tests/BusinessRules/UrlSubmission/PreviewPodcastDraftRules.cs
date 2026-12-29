using AutoFixture;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Catalogue.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>A promote preview writes nothing, a file key claim included (#2172).</summary>
public class PreviewPodcastDraftRules
{
    private readonly AutoMocker _mocker = new();
    private readonly Fixture _fixture = new();

    [Fact(DisplayName = "a podcast drafted for a preview has its name and no file key, and no file key is claimed")]
    public void drafted_podcast_claims_no_file_key()
    {
        // Arrange
        var name = _fixture.Create<string>();
        var sut = _mocker.CreateInstance<PodcastFactory>();

        // Act
        var podcast = sut.Draft(name);

        // Assert
        podcast.Name.Should().Be(name);
        podcast.FileKey.Should().BeEmpty();
        _mocker.GetMock<IFileKeyAllocator>().VerifyNoOtherCalls();
    }
}
