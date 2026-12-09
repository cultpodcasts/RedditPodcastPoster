using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using RedditPodcastPoster.Catalogue.Extensions;
using RedditPodcastPoster.EpisodeLookup.Extensions;
using RedditPodcastPoster.Episodes.Extensions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Extensions;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.Registration;

/// <summary>Registration of the staged submission service and its flag (#1211 / S6).</summary>
public class StagedSubmissionRegistrationRules
{
    [Fact(DisplayName =
        "the staged submission service resolves in a scope with ValidateScopes on, and submitStaging is off by default")]
    public void ServiceResolvesInScopeWithFlagOffByDefault()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddEpisodesDomain().AddEpisodeLookup();
        services.AddUrlSubmission();
        services.AddSingleton(Mock.Of<IUrlSubmitter>());
        services.AddSingleton(Mock.Of<IUrlCategoriser>());
        services.AddSingleton(Mock.Of<IEpisodeUrlRouter>());
        services.AddSingleton(Mock.Of<IStagedSubmissionRepository>());
        services.AddSingleton(Mock.Of<IPodcastRepository>());
        services.AddSingleton(Mock.Of<ITvShowRepository>());
        services.AddSingleton(Mock.Of<INewsOrganisationRepository>());
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // Act
        using var scope = provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IStagedSubmissionService>();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<SubmitStagingOptions>>().Value;

        // Assert
        service.Should().BeOfType<StagedSubmissionService>();
        options.Enabled.Should().BeFalse();
    }
}
