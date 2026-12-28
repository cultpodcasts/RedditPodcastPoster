using Api;
using Api.Handlers.Discovery;
using Api.Handlers.DiscoverySchedule;
using Api.Handlers.Episodes;
using Api.Handlers.Homepage;
using Api.Handlers.News;
using Api.Handlers.People;
using Api.Handlers.Films;
using Api.Handlers.Catalogue;
using Api.Handlers.Podcasts;
using Api.Handlers.Public;
using Api.Handlers.TvShows;
using Api.Handlers.PushSubscriptions;
using Api.Handlers.SearchIndex;
using Api.Handlers.Subjects;
using Api.Handlers.SubmitUrl;
using Api.Handlers.SupportedLanguages;
using Api.Handlers.TitleCasingRules;
using Api.Handlers.XPostOrder;
using FluentAssertions;
using Xunit;

namespace FunctionHost.Tests;

public class ApiIocTests
{
    public static IEnumerable<object[]> EntryPoints =>
    [
        [typeof(IGetPodcastHandler)],
        [typeof(IGetPodcastMergePreviewHandler)],
        [typeof(IPostPodcastHandler)],
        [typeof(IGetTvShowHandler)],
        [typeof(IPostTvShowHandler)],
        [typeof(IGetTvShowEpisodeHandler)],
        [typeof(IPostTvShowEpisodeHandler)],
        [typeof(IPostNewsShowCreateHandler)],
        [typeof(IGetNewsShowHandler)],
        [typeof(IPostNewsShowHandler)],
        [typeof(IGetNewsOrganisationShowsHandler)],
        [typeof(IDeleteNewsOrganisationHandler)],
        [typeof(IPostNewsReportNewsShowMoveHandler)],
        [typeof(IPostTvShowNewsShowMoveHandler)],
        [typeof(ICatalogueIndexHandler)],
        [typeof(IGetFilmHandler)],
        [typeof(IPostFilmHandler)],
        [typeof(IIndexPodcastHandler)],
        [typeof(IRenamePodcastHandler)],
        [typeof(ICatalogueRenameHandler)],
        [typeof(IGetEpisodeHandler)],
        [typeof(IGetOutgoingEpisodesHandler)],
        [typeof(IGetAwaitingApprovalEpisodesHandler)],
        [typeof(IPostEpisodeHandler)],
        [typeof(IPublishEpisodeHandler)],
        [typeof(IDeleteEpisodeHandler)],
        [typeof(IGetPublicEpisodeHandler)],
        [typeof(IPublishHomepageHandler)],
        [typeof(ICreatePushSubscriptionHandler)],
        [typeof(IRunSearchIndexHandler)],
        [typeof(IPostSubmitUrlHandler)],
        [typeof(IGetSubmitUrlLookupHandler)],
        [typeof(IGetSubjectHandler)],
        [typeof(IPostSubjectHandler)],
        [typeof(IPutSubjectHandler)],
        [typeof(IGetAllPeopleHandler)],
        [typeof(IGetPersonHandler)],
        [typeof(IPostPersonHandler)],
        [typeof(IPutPersonHandler)],
        [typeof(IGetDiscoveryCurationHandler)],
        [typeof(IPostDiscoveryCurationHandler)],
        [typeof(IGetDiscoveryScheduleHandler)],
        [typeof(IPutDiscoveryScheduleHandler)],
        [typeof(IGetXPostOrderHandler)],
        [typeof(IPutXPostOrderHandler)],
        [typeof(IGetXPostQueueHandler)],
        [typeof(IGetSupportedLanguagesHandler)],
        [typeof(IPostSupportedLanguagesHandler)],
        [typeof(IDeleteSupportedLanguagesHandler)],
        [typeof(IGetNeutralCulturesHandler)],
        [typeof(IGetTitleCasingRulesByLanguageHandler)],
        [typeof(IPostTitleCasingRulesLowerCaseTermHandler)],
        [typeof(IDeleteTitleCasingRulesLowerCaseTermHandler)],
        [typeof(IPostTitleCasingRulesKnownTermHandler)],
        [typeof(IDeleteTitleCasingRulesKnownTermHandler)],
    ];

    [Theory(DisplayName = "Api_host_resolves_entry_point")]
    [MemberData(nameof(EntryPoints))]
    public async Task Api_host_resolves_entry_point(Type entryPointType)
    {
        // Arrange
        var services = FunctionHostTestSupport.CreateServiceCollection(Ioc.ConfigureServices);

        var act = async () => await FunctionHostTestSupport.ValidateEntryPointAsync(services, entryPointType);

        await act.Should().NotThrowAsync();
    }
}
