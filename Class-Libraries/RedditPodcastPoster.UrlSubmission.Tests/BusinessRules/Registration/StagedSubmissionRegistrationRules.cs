using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Catalogue.Extensions;
using RedditPodcastPoster.EpisodeLookup.Extensions;
using RedditPodcastPoster.Episodes.Extensions;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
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
        services.AddSingleton(Mock.Of<IStagedSubmissionClaimStore>());
        services.AddSingleton(Mock.Of<IPodcastRepository>());
        services.AddSingleton(Mock.Of<ITvShowRepository>());
        services.AddSingleton(Mock.Of<INewsOrganisationRepository>());
        services.AddSingleton(Mock.Of<ICatalogueOwnershipGuard>());
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // Act
        using var scope = provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IStagedSubmissionService>();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<SubmitStagingOptions>>().Value;

        // Assert
        service.Should().BeOfType<StagedSubmissionService>();
        options.Enabled.Should().BeFalse();
    }

    [Fact(DisplayName =
        "the staged commit and its catalogue writer resolve in a scope with ValidateScopes on, so a commit can be composed with submitStaging off")]
    public void CommitServicesResolveInScope()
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
        services.AddSingleton(Mock.Of<IStagedSubmissionClaimStore>());
        services.AddSingleton(Mock.Of<IPodcastRepository>());
        services.AddSingleton(Mock.Of<IEpisodeRepository>());
        services.AddSingleton(Mock.Of<IFilmRepository>());
        services.AddSingleton(Mock.Of<ITvShowRepository>());
        services.AddSingleton(Mock.Of<ITvShowEpisodeRepository>());
        services.AddSingleton(Mock.Of<INewsOrganisationRepository>());
        services.AddSingleton(Mock.Of<INewsReportRepository>());
        services.AddSingleton(Mock.Of<INewsShowRepository>());
        services.AddSingleton(Mock.Of<IFileKeyAllocator>());
        services.AddSingleton(Mock.Of<ICatalogueIdentityEnricher>());
        services.AddSingleton(Mock.Of<ILookupRepository>());
        services.AddSingleton(Mock.Of<ICatalogueOwnershipGuard>());
        services.AddSingleton(Mock.Of<ICatalogueParentLookup>());
        services.AddSingleton(Mock.Of<ICatalogueParentFromOwnerCreator>());
        services.AddSingleton(Mock.Of<IHeroEpisodePromoter>());
        services.AddSingleton(Mock.Of<IStagedSubmissionSearchUploader>());
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // Act
        using var scope = provider.CreateScope();
        var committer = scope.ServiceProvider.GetRequiredService<IStagedSubmissionCommitter>();
        var writer = scope.ServiceProvider.GetRequiredService<IStagedSubmissionCommitWriter>();

        // Assert
        committer.Should().BeOfType<StagedSubmissionCommitter>();
        writer.Should().BeOfType<StagedSubmissionCommitWriter>();
    }
}
