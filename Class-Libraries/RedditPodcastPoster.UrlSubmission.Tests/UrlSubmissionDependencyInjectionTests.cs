using RedditPodcastPoster.EpisodeLookup.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FluentAssertions;
using Moq;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Catalogue.Extensions;
using RedditPodcastPoster.Episodes.Extensions;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Categorisers;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Enrichers;
using RedditPodcastPoster.UrlSubmission.Extensions;
using RedditPodcastPoster.UrlSubmission.Processors;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Submitters;

namespace RedditPodcastPoster.UrlSubmission.Tests;

public class UrlSubmissionDependencyInjectionTests
{
    [Fact(DisplayName =
        "AddUrlSubmission resolves IEpisodeEnricher when episodes domain is registered at the composition root.")]
    public void EpisodeEnricher_resolves_when_episodes_domain_registered_explicitly()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddEpisodesDomain().AddEpisodeLookup();
        services.AddUrlSubmission();

        // Act
        using var provider = services.BuildServiceProvider();
        var enricher = provider.GetRequiredService<IEpisodeEnricher>();

        // Assert
        enricher.Should().BeOfType<EpisodeEnricher>();
    }

    [Fact(DisplayName =
        "AddUrlSubmission does not resolve IEpisodeEnricher without episodes domain, because callers must register it at the root.")]
    public void EpisodeEnricher_fails_without_episodes_domain()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddUrlSubmission();
        using var provider = services.BuildServiceProvider();

        // Act
        var act = () => provider.GetRequiredService<IEpisodeEnricher>();

        // Assert
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact(DisplayName =
        "AddUrlSubmission registers URL membership lookup so submit GET can classify stored episode URLs without ingest.")]
    public void AddUrlSubmission_registers_url_membership_lookup()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddUrlSubmission();

        // Assert
        services.Should().Contain(d => d.ServiceType == typeof(IUrlMembershipLookup));
        services.Should().Contain(d => d.ServiceType == typeof(IUrlSubmitter));
        services.Should().Contain(d => d.ServiceType == typeof(ICatalogueKindSubmitter));
    }

    [Fact(DisplayName =
        "AddUrlSubmission registers the no-op redirect-name guard by default, and a guard a host registers after it (the Api's) replaces it, " +
        "so the hosts that call AddUrlSubmission without the redirect store (the SubmitUrl and EnrichExistingEpisodes console apps) run unchanged and never block a create (#1792).")]
    public async Task default_name_guard_is_a_no_op_and_a_host_registration_wins()
    {
        // Arrange
        var defaults = new ServiceCollection();
        defaults.AddUrlSubmission();
        var overridden = new ServiceCollection();
        overridden.AddUrlSubmission();
        overridden.AddScoped<ICatalogueParentNameGuard, BlockingGuard>();
        using var defaultProvider = defaults.BuildServiceProvider();
        using var overriddenProvider = overridden.BuildServiceProvider();

        // Act
        var defaultCheck = await defaultProvider.GetRequiredService<ICatalogueParentNameGuard>()
            .Check(CatalogueCreationKind.TvShow, "any name");
        var overriddenGuard = overriddenProvider.GetRequiredService<ICatalogueParentNameGuard>();

        // Assert
        defaultProvider.GetRequiredService<ICatalogueParentNameGuard>().Should().BeOfType<NoOpCatalogueParentNameGuard>();
        defaultCheck.IsClear.Should().BeTrue();
        overriddenGuard.Should().BeOfType<BlockingGuard>();
    }

    private sealed class BlockingGuard : ICatalogueParentNameGuard
    {
        public Task<CatalogueParentNameCheck> Check(
            CatalogueCreationKind kind, string name, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CatalogueParentNameCheck(CatalogueParentNameOutcome.Blocked));
    }

    [Fact(DisplayName =
        "AddUrlSubmission resolves the catalogue submitter without a caller options registration, " +
        "and the flag stays off when the submit content-type section is absent.")]
    public void catalogue_submitter_resolves_without_caller_options_and_flag_stays_off()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton(Mock.Of<IFilmRepository>());
        services.AddSingleton(Mock.Of<ITvShowRepository>());
        services.AddSingleton(Mock.Of<ITvShowEpisodeRepository>());
        services.AddSingleton(Mock.Of<INewsOrganisationRepository>());
        services.AddSingleton(Mock.Of<INewsReportRepository>());
        services.AddSingleton(Mock.Of<INonPodcastServiceAdapterResolver>());
        // Hosts get this from AddPodcastServices (Null) or AddEdgeApiClient.
        services.AddSingleton(Mock.Of<IHeroEpisodePromoter>());
        // Hosts get this from AddRepositories.
        services.AddSingleton(Mock.Of<IFileKeyAllocator>());
        services.AddSingleton(Mock.Of<RedditPodcastPoster.Subjects.Enrichers.ISubjectEnricher>());
        services.AddSingleton(Mock.Of<RedditPodcastPoster.Subjects.Factories.ISubjectEnrichmentOptionsFactory>());
        // Catalogue identity comes from AddCatalogueServices at the composition root, not AddUrlSubmission.
        services.AddSingleton(Mock.Of<ICatalogueIdentityEnricher>());
        // #1430: identity metadata (TMDB) also comes from AddCatalogueServices.
        services.AddSingleton(Mock.Of<RedditPodcastPoster.Catalogue.Identity.IIdentityMetadataEnricher>());
        services.AddUrlSubmission();
        // AddUrlSubmission registers the real guest enricher (people repository); the composition under test only needs it resolvable.
        services.AddSingleton(Mock.Of<RedditPodcastPoster.People.Enrichers.IEpisodeGuestEnricher>());

        // Act
        using var provider = services.BuildServiceProvider();
        var submitter = provider.GetRequiredService<ICatalogueKindSubmitter>();
        var options = provider.GetRequiredService<IOptions<SubmitContentTypesOptions>>().Value;

        // Assert
        submitter.Should().BeOfType<CatalogueKindSubmitter>();
        options.Enabled.Should().BeFalse();
    }

    [Fact(DisplayName =
        "AddCatalogueServices plus AddUrlSubmission (the Api, SubmitUrl and EnrichExisting composition) " +
        "resolves the catalogue submitter with the real catalogue identity enricher.")]
    public void catalogue_submitter_resolves_with_catalogue_services_registered_at_root()
    {
        // Arrange
        var services = CatalogueSubmitterDependencies();
        services.AddCatalogueServices();
        services.AddUrlSubmission();
        // AddUrlSubmission registers the real guest enricher (people repository); the composition under test only needs it resolvable.
        services.AddSingleton(Mock.Of<RedditPodcastPoster.People.Enrichers.IEpisodeGuestEnricher>());

        // Act
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        var enricher = scope.ServiceProvider.GetRequiredService<ICatalogueIdentityEnricher>();
        var submitter = scope.ServiceProvider.GetRequiredService<ICatalogueKindSubmitter>();

        // Assert
        enricher.Should().BeOfType<CatalogueIdentityEnricher>();
        submitter.Should().BeOfType<CatalogueKindSubmitter>();
    }

    [Fact(DisplayName =
        "AddUrlSubmission does not resolve the catalogue submitter without AddCatalogueServices, " +
        "because callers must register catalogue identity at the root.")]
    public void catalogue_submitter_fails_without_catalogue_services()
    {
        // Arrange
        var services = CatalogueSubmitterDependencies();
        services.AddUrlSubmission();
        using var provider = services.BuildServiceProvider();

        // Act
        var act = () => provider.GetRequiredService<ICatalogueKindSubmitter>();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{nameof(ICatalogueIdentityEnricher)}*");
    }

    private static ServiceCollection CatalogueSubmitterDependencies()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton(Mock.Of<IFilmRepository>());
        services.AddSingleton(Mock.Of<ITvShowRepository>());
        services.AddSingleton(Mock.Of<ITvShowEpisodeRepository>());
        services.AddSingleton(Mock.Of<INewsOrganisationRepository>());
        services.AddSingleton(Mock.Of<INewsReportRepository>());
        services.AddSingleton(Mock.Of<INonPodcastServiceAdapterResolver>());
        // Hosts get this from AddPodcastServices (Null) or AddEdgeApiClient.
        services.AddSingleton(Mock.Of<IHeroEpisodePromoter>());
        // Hosts get this from AddRepositories.
        services.AddSingleton(Mock.Of<IFileKeyAllocator>());
        services.AddSingleton(Mock.Of<RedditPodcastPoster.Subjects.Enrichers.ISubjectEnricher>());
        services.AddSingleton(Mock.Of<RedditPodcastPoster.Subjects.Factories.ISubjectEnrichmentOptionsFactory>());
        return services;
    }
}
