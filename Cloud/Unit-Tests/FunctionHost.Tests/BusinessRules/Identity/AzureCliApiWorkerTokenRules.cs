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

    [Fact(DisplayName =
        "A console does not start the Azure CLI again after a failed sign-in in the same run, so a long run does " +
        "not repeat it for every promotion.")]
    public async Task failed_sign_in_is_not_retried()
    {
        // Arrange
        _credential
            .Setup(c => c.GetTokenAsync(It.IsAny<TokenRequestContext>(), It.IsAny<CancellationToken>()))
            .Throws(new InvalidOperationException("not signed in"));
        var sut = _mocker.CreateInstance<AzureCliApiWorkerToken>();
        var first = () => sut.GetToken(CancellationToken.None);
        await first.Should().ThrowAsync<InvalidOperationException>();

        // Act
        var second = () => sut.GetToken(CancellationToken.None);

        // Assert
        await second.Should().ThrowAsync<InvalidOperationException>().WithMessage("*az login*");
        _credential.Verify(
            c => c.GetTokenAsync(It.IsAny<TokenRequestContext>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A console allows a slow Azure CLI start a full minute, so a cold start does not skip the promotion.")]
    public void cli_is_given_a_minute()
    {
        // Arrange
        var tenantId = _fixture.Create<Guid>().ToString();

        // Act
        var options = AzureCliCredentialFactory.CredentialOptions(tenantId);

        // Assert
        options.ProcessTimeout.Should().Be(TimeSpan.FromSeconds(60));
        options.TenantId.Should().Be(tenantId);
    }
}
