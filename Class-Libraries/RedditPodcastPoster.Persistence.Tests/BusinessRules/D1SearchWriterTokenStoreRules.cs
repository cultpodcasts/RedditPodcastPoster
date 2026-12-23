using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Search;
using RedditPodcastPoster.Persistence.Lookups;
using RedditPodcastPoster.Persistence.Providers;

namespace RedditPodcastPoster.Persistence.Tests.BusinessRules;

public class D1SearchWriterTokenStoreRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "When no D1 writer token has been stored, then reading it returns null, because the writer then requests one.")]
    public async Task missing_token_reads_as_null()
    {
        // Arrange
        _mocker.GetMock<Container>()
            .Setup(x => x.ReadItemAsync<D1SearchWriterToken>(It.IsAny<string>(), It.IsAny<PartitionKey>(),
                It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException("synthetic", HttpStatusCode.NotFound, 0, string.Empty, 0));
        var sut = _mocker.CreateInstance<D1SearchWriterTokenStore>();

        // Act
        var token = await sut.GetAsync();

        // Assert
        token.Should().BeNull();
    }

    [Fact(DisplayName =
        "When the D1 writer token is saved, then it is upserted into LookUps under its fixed singleton id, because " +
        "every process reads that one document.")]
    public async Task save_upserts_singleton_by_fixed_id()
    {
        // Arrange
        var token = new D1SearchWriterToken { AccessToken = _fixture.CreateTitle() };
        var sut = _mocker.CreateInstance<D1SearchWriterTokenStore>();

        // Act
        await sut.SaveAsync(token);

        // Assert
        _mocker.GetMock<Container>().Verify(x => x.UpsertItemAsync(
            token,
            new PartitionKey(D1SearchWriterToken._Id.ToString()),
            It.IsAny<ItemRequestOptions>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "When a token document with another id is saved, then the save is refused, because there is only one D1 " +
        "writer token.")]
    public async Task save_refuses_other_ids()
    {
        // Arrange
        var token = new D1SearchWriterToken { Id = _fixture.CreateGuid() };
        var sut = _mocker.CreateInstance<D1SearchWriterTokenStore>();

        // Act
        var act = () => sut.SaveAsync(token);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact(DisplayName =
        "When the D1 writer token is written to Cosmos, then it carries a ttl, because Cosmos must delete an expired " +
        "credential.")]
    public void stored_document_carries_ttl()
    {
        // Arrange
        var token = new D1SearchWriterToken { TimeToLiveSeconds = _fixture.Create<int>() };

        // Act
        var json = JsonSerializer.SerializeToElement(
            token, new JsonSerializerOptionsProvider().GetJsonSerializerOptions());

        // Assert
        json.GetProperty("ttl").GetInt32().Should().Be(token.TimeToLiveSeconds);
    }

    [Fact(DisplayName =
        "The D1 writer token is not file-keyed and its ToString does not contain it, because it is a credential that " +
        "must not reach the LookUps backup, an export or a log.")]
    public void token_cannot_be_exported_or_printed()
    {
        // Arrange
        var token = new D1SearchWriterToken { AccessToken = _fixture.CreateTitle() };

        // Act
        var text = token.ToString();

        // Assert
        typeof(IFileKeyed).IsAssignableFrom(typeof(D1SearchWriterToken)).Should().BeFalse();
        text.Should().NotContain(token.AccessToken);
    }
}
