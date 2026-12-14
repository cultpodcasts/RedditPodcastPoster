using Api;
using Api.Services.Catalogue;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.UrlSubmission.Processors;
using RedditPodcastPoster.UrlSubmission.Services;
using Xunit;

namespace FunctionHost.Tests.Api;

public class UrlSubmitNameGuardRegistrationTests
{
    [Fact(DisplayName =
        "Api IoC: with ValidateOnBuild on, the URL-submit creation sites resolve and the redirect-backed guard replaces the no-op default, so only the Api checks redirect sources on URL submit (#1792).")]
    public async Task api_resolves_the_redirect_backed_name_guard()
    {
        // Arrange
        var services = FunctionHostTestSupport.CreateServiceCollection(Ioc.ConfigureServices);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();

        // Act
        var guard = scope.ServiceProvider.GetRequiredService<ICatalogueParentNameGuard>();
        var kindSubmitter = scope.ServiceProvider.GetRequiredService<ICatalogueKindSubmitter>();
        var creator = scope.ServiceProvider.GetRequiredService<ICatalogueParentFromOwnerCreator>();

        // Assert
        guard.Should().BeOfType<CatalogueParentNameGuardAdapter>();
        kindSubmitter.Should().BeOfType<CatalogueKindSubmitter>();
        creator.Should().BeOfType<CatalogueParentFromOwnerCreator>();
    }
}
