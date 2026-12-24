using FluentAssertions;
using Index;
using Poster;
using AddAudioPodcast;
using CosmosDbDownloader;
using CreateSearchIndex;
using D1SearchReconcile;
using TvShowEpisodeListDiff;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using EnrichExistingEpisodesFromPodcastServices;
using EpisodeLanguageRedetectApply;
using EpisodeLanguageRedetectReport;
using RemovedContentReport;
using SubmitUrl;
using Xunit;

namespace ConsoleApps.Composition.Tests;

public class ConsoleAppCompositionTests
{
    [Fact(DisplayName =
        "Index console app: its service registration resolves IndexProcessor, because a missing registration " +
        "(e.g. IBBCPageMetaDataExtractor needed by BbcNonPodcastServiceAdapter) crashes Index.exe at startup before it indexes anything.")]
    public async Task index_console_services_resolve_index_processor()
    {
        // Arrange
        var services = ConsoleAppCompositionSupport.CreateServiceCollection(s => s.AddIndexConsoleServices());

        // Act
        var act = async () => await ConsoleAppCompositionSupport.ResolveEntryPointAsync(services, typeof(IndexProcessor));

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact(DisplayName =
        "Poster console app: its service registration resolves PostProcessor, because any missing registration " +
        "would crash Poster.exe at startup before it posts anything.")]
    public async Task poster_console_services_resolve_post_processor()
    {
        // Arrange
        var services = ConsoleAppCompositionSupport.CreateServiceCollection(s => s.AddPosterConsoleServices());

        // Act
        var act = async () => await ConsoleAppCompositionSupport.ResolveEntryPointAsync(services, typeof(PostProcessor));

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact(DisplayName =
        "AddAudioPodcast console app: its service registration resolves AddAudioPodcastProcessor, because any missing " +
        "registration would crash AddAudioPodcast.exe at startup before it adds anything.")]
    public async Task add_audio_podcast_console_services_resolve_processor()
    {
        // Arrange
        var services = ConsoleAppCompositionSupport.CreateServiceCollection(s => s.AddAddAudioPodcastConsoleServices());

        // Act
        var act = async () => await ConsoleAppCompositionSupport.ResolveEntryPointAsync(services, typeof(AddAudioPodcastProcessor));

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Theory(DisplayName =
        "SubmitUrl console app: its service registration resolves SubmitUrlProcessor for both enrichers, because a missing " +
        "registration (for example AddCatalogueServices) would crash SubmitUrl.exe at startup before it submits a URL.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task submit_url_console_services_resolve_processor(bool useRefreshMetaEnricher)
    {
        // Arrange
        var services = ConsoleAppCompositionSupport.CreateServiceCollection(
            s => s.AddSubmitUrlConsoleServices(useRefreshMetaEnricher));

        // Act
        var act = async () => await ConsoleAppCompositionSupport.ResolveEntryPointAsync(services, typeof(SubmitUrlProcessor));

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact(DisplayName =
        "EnrichExistingEpisodesFromPodcastServices console app: its service registration resolves EnrichPodcastEpisodesProcessor, " +
        "because a missing registration would crash the CLI at startup before it enriches anything.")]
    public async Task enrich_existing_episodes_console_services_resolve_processor()
    {
        // Arrange
        var services = ConsoleAppCompositionSupport.CreateServiceCollection(
            s => s.AddEnrichExistingEpisodesConsoleServices());

        // Act
        var act = async () =>
            await ConsoleAppCompositionSupport.ResolveEntryPointAsync(services, typeof(EnrichPodcastEpisodesProcessor));

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact(DisplayName =
        "D1SearchReconcile console app: its service registration resolves the reconciler, because a missing registration " +
        "would crash the backfill at startup before it reads anything.")]
    public async Task d1_search_reconcile_console_services_resolve_reconciler()
    {
        // Arrange
        var services = ConsoleAppCompositionSupport.CreateServiceCollection(s => s.AddD1SearchReconcileConsoleServices());

        // Act
        var act = async () => await ConsoleAppCompositionSupport.ResolveEntryPointAsync(services, typeof(ID1SearchReconciler));

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact(DisplayName =
        "EpisodeLanguageRedetectReport console app: its service registration resolves the processor and the detector " +
        "behind it, because a missing registration would crash the read-only report at startup.")]
    public async Task episode_language_redetect_report_console_services_resolve_processor()
    {
        // Arrange
        var services = ConsoleAppCompositionSupport.CreateServiceCollection(
            s => s.AddEpisodeLanguageRedetectReportConsoleServices());

        // Act
        var act = async () =>
            await ConsoleAppCompositionSupport.ResolveEntryPointAsync(services, typeof(LanguageRedetectReportProcessor));

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact(DisplayName =
        "EpisodeLanguageRedetectApply console app: its service registration resolves the processor and the curator " +
        "client behind it, because a missing registration would crash the apply at startup.")]
    public async Task episode_language_redetect_apply_console_services_resolve_processor()
    {
        // Arrange
        var services = ConsoleAppCompositionSupport.CreateServiceCollection(
            s => s.AddEpisodeLanguageRedetectApplyConsoleServices());

        // Act
        var act = async () =>
            await ConsoleAppCompositionSupport.ResolveEntryPointAsync(services, typeof(LanguageApplyProcessor));

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact(DisplayName =
        "RemovedContentReport console app: its service registration resolves the processor and the YouTube reader " +
        "behind it, because a missing registration would crash the read-only report at startup.")]
    public async Task removed_content_report_console_services_resolve_processor()
    {
        // Arrange
        var services = ConsoleAppCompositionSupport.CreateServiceCollection(
            s => s.AddRemovedContentReportConsoleServices());

        // Act
        var act = async () =>
        {
            await ConsoleAppCompositionSupport.ResolveEntryPointAsync(services, typeof(RemovedContentReportProcessor));
            await ConsoleAppCompositionSupport.ResolveEntryPointAsync(services, typeof(IYouTubeVideoStatusReader));
        };

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact(DisplayName =
        "TvShowEpisodeListDiff console app: its service registration resolves the processor and the diff behind it, " +
        "because a missing registration (repositories, TheTVDB client, clock) would crash every run at startup.")]
    public async Task tv_show_episode_list_diff_console_services_resolve_processor()
    {
        // Arrange
        var services = ConsoleAppCompositionSupport.CreateServiceCollection(
            s => s.AddTvShowEpisodeListDiffConsoleServices());

        // Act
        var act = async () =>
        {
            await ConsoleAppCompositionSupport.ResolveEntryPointAsync(
                services, typeof(global::TvShowEpisodeListDiff.Processor));
            await ConsoleAppCompositionSupport.ResolveEntryPointAsync(
                services, typeof(RedditPodcastPoster.Catalogue.TvShows.ITvShowEpisodeListDiff));
        };

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact(DisplayName =
        "TvShowEpisodeListDiff --json writes enums as their names, because a number breaks when the enum is " +
        "reordered and tells a reader nothing.")]
    public void tv_show_episode_list_diff_json_writes_enums_as_strings()
    {
        // Arrange
        var report = new RedditPodcastPoster.Catalogue.TvShows.TvShowEpisodeListDiffReport(
            Guid.NewGuid(), "show", null,
            RedditPodcastPoster.Catalogue.TvShows.TvShowEpisodeListDiffStatus.UpstreamEmpty,
            null, 0, 0, [], [], 0, 0, 0, 0);

        // Act
        var json = global::TvShowEpisodeListDiff.Processor.ToJson([report]);

        // Assert
        json.Should().Contain("\"Status\": \"UpstreamEmpty\"");
    }

    [Fact(DisplayName =
        "CreateSearchIndex console app: its service registration resolves CreateSearchIndexProcessor and the film push " +
        "behind it, because a missing registration (films repository, watermark store, film search client) would crash " +
        "every CreateSearchIndex run at startup, not only teardowns.")]
    public async Task create_search_index_console_services_resolve_processor()
    {
        // Arrange
        var services = ConsoleAppCompositionSupport.CreateServiceCollection(s => s.AddCreateSearchIndexConsoleServices());

        // Act
        var act = async () =>
        {
            await ConsoleAppCompositionSupport.ResolveEntryPointAsync(services, typeof(CreateSearchIndexProcessor));
            await ConsoleAppCompositionSupport.ResolveEntryPointAsync(services, typeof(IRebuildFilmPush));
        };

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact(DisplayName =
        "CosmosDbDownloader console app: its service registration resolves the downloader with every repository it " +
        "reads (news shows, file-key claim reader, discovery submissions), because a container added to the backup " +
        "without its registration would only fail at the operator's first run.")]
    public async Task cosmos_db_downloader_services_resolve_downloader()
    {
        // Arrange
        var services = ConsoleAppCompositionSupport.CreateServiceCollection(s => s.AddCosmosDbDownloaderServices());

        // Act
        var act = async () => await ConsoleAppCompositionSupport.ResolveEntryPointAsync(
            services, typeof(CosmosDbDownloader.CosmosDbDownloader));

        // Assert
        await act.Should().NotThrowAsync();
    }
}
