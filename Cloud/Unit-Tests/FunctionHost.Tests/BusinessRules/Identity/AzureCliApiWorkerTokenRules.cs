using AutoFixture;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.EdgeApi.Identity;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Identity;

public class AzureCliApiWorkerTokenRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Mock<TokenCredential> _credential = new();
    private DateTimeOffset _expiresOn = DateTimeOffset.UtcNow.AddHours(1);

    public AzureCliApiWorkerTokenRules()
    {
        _mocker.Use<IOptions<EntraOptions>>(Options.Create(new EntraOptions
        {
            Scope = $"api://{_fixture.Create<Guid>()}/.default"
        }));
        _credential
            .Setup(c => c.GetTokenAsync(It.IsAny<TokenRequestContext>(), It.IsAny<CancellationToken>()))
            .Returns(() => new ValueTask<AccessToken>(new AccessToken(_fixture.Create<string>(), _expiresOn)));
        _mocker.GetMock<IAzureCliCredentialFactory>()
            .Setup(f => f.Create(It.IsAny<string?>()))
            .Returns(_credential.Object);
    }

    [Fact(DisplayName =
        "A console reuses the developer's token while it is valid, because each Azure CLI token request starts " +
        "an az process.")]
    public async Task valid_token_is_reused()
    {
        // Arrange
        var sut = _mocker.CreateInstance<AzureCliApiWorkerToken>();
        var first = await sut.GetToken(CancellationToken.None);

        // Act
        var second = await sut.GetToken(CancellationToken.None);

        // Assert
        second.Should().Be(first);
    }

    [Fact(DisplayName = "A console gets a new token when the held one is within five minutes of expiry.")]
    public async Task expiring_token_is_replaced()
    {
        // Arrange
        _expiresOn = DateTimeOffset.UtcNow.AddMinutes(4);
        var sut = _mocker.CreateInstance<AzureCliApiWorkerToken>();
        var first = await sut.GetToken(CancellationToken.None);

        // Act
        var second = await sut.GetToken(CancellationToken.None);

        // Assert
        second.Should().NotBe(first);
    }
}
