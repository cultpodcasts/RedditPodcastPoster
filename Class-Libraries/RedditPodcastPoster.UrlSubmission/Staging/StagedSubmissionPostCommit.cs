using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Episodes.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Processors;

namespace RedditPodcastPoster.UrlSubmission.Staging;

/// <summary>
/// Reads the committed child and its parent back and runs the same search document and hero auto-promote a direct
/// submit runs (#1684 step 4). Best effort: a missing item, a failed upload or a failed promote is logged and reported
/// as not done, and the commit stays Committed.
/// <para>
/// A podcast episode is indexed by its id (the same call a direct submit makes) and hero-checked on its podcast. A TV
/// episode or news report is indexed from its parent (the same <see cref="CatalogueSearchSource"/> the kind submit
/// builds) and hero-checked on that parent. A news report under a news show is indexed from the show, with the owning
/// news organisation as its series name. A film is indexed only.
/// </para>
/// </summary>
public sealed class StagedSubmissionPostCommit(
    IPodcastRepository podcasts,
    IEpisodeRepository episodes,
    IFilmRepository films,
    ITvShowRepository tvShows,
    ITvShowEpisodeRepository tvShowEpisodes,
    INewsOrganisationRepository newsOrganisations,
    INewsShowRepository newsShows,
    INewsReportRepository newsReports,
    IHeroEpisodePromoter heroEpisodePromoter,
    IStagedSubmissionSearchUploader searchUploader,
    TimeProvider timeProvider,
    ILogger<StagedSubmissionPostCommit> logger,
    ILogger<HeroAutoPromote> heroLogger) : IStagedSubmissionPostCommit
{
    public async Task<StagedPostCommitResult> RunAsync(StagedCommittedItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Kind switch
        {
            ContentKind.Film => await IndexFilm(item.ChildId, cancellationToken),
            ContentKind.Episode => await IndexAndHeroPodcastEpisode(item, cancellationToken),
            ContentKind.TvShowEpisode when item.ParentKind == StagedSubmissionParentKind.TvShow && item.ParentId is { } showId
                => await IndexAndHeroTvEpisode(showId, item.ChildId, cancellationToken),
            ContentKind.NewsReport when item.ParentKind == StagedSubmissionParentKind.NewsOrganisation && item.ParentId is { } organisationId
                => await IndexAndHeroNewsReport(organisationId, item.ChildId, cancellationToken),
            ContentKind.NewsReport when item.ParentKind == StagedSubmissionParentKind.NewsShow && item.ParentId is { } newsShowId
                => await IndexAndHeroNewsShowReport(newsShowId, item.ChildId, cancellationToken),
            _ => new StagedPostCommitResult(Indexed: false, HeroChecked: false)
        };
    }

    private async Task<StagedPostCommitResult> IndexFilm(Guid filmId, CancellationToken cancellationToken)
    {
        var film = await films.GetFilm(filmId);
        if (film is null)
        {
            logger.LogWarning("Committed film {FilmId} not found for the post-commit index.", filmId);
            return new StagedPostCommitResult(Indexed: false, HeroChecked: false);
        }

        var indexed = await UploadSafely(() => searchUploader.UploadFilmAsync(film, cancellationToken), filmId);
        return new StagedPostCommitResult(indexed, HeroChecked: false);
    }

    private async Task<StagedPostCommitResult> IndexAndHeroPodcastEpisode(StagedCommittedItem item, CancellationToken cancellationToken)
    {
        if (item.ParentId is not { } podcastId)
        {
            return new StagedPostCommitResult(Indexed: false, HeroChecked: false);
        }

        var podcast = await podcasts.GetPodcast(podcastId);
        var episode = await episodes.GetEpisode(podcastId, item.ChildId);
        if (podcast is null || episode is null)
        {
            logger.LogWarning("Committed episode {EpisodeId} not found for the post-commit index and hero check.", item.ChildId);
            return new StagedPostCommitResult(Indexed: false, HeroChecked: false);
        }

        var indexed = await UploadSafely(
            () => searchUploader.UploadPodcastEpisodeAsync(item.ChildId, cancellationToken), item.ChildId);
        await CatalogueHeroAutoPromotion.PromoteIfEligible(
            heroLogger, heroEpisodePromoter, timeProvider, podcast, episode, item.ChildId, EpisodeCreationSource.SubmitUrl);
        return new StagedPostCommitResult(indexed, HeroChecked: true);
    }

    private async Task<StagedPostCommitResult> IndexAndHeroTvEpisode(Guid showId, Guid episodeId, CancellationToken cancellationToken)
    {
        var show = await tvShows.GetTvShow(showId);
        var episode = await tvShowEpisodes.GetTvShowEpisode(showId, episodeId);
        if (show is null || episode is null)
        {
            logger.LogWarning("Committed TV episode {EpisodeId} not found for the post-commit index.", episodeId);
            return new StagedPostCommitResult(Indexed: false, HeroChecked: false);
        }

        var transient = (show.Indexing ?? new CatalogueIndexingSource()).ToTransientPodcast(show);
        var source = new CatalogueSearchSource(
            transient,
            CatalogueParentKnownEpisodes.ToEpisode(episode, transient),
            CatalogueParentKind.TvShow);
        return await IndexAndHero(source, episodeId, cancellationToken);
    }

    private async Task<StagedPostCommitResult> IndexAndHeroNewsReport(Guid organisationId, Guid reportId, CancellationToken cancellationToken)
    {
        var organisation = await newsOrganisations.GetNewsOrganisation(organisationId);
        var report = await newsReports.GetNewsReport(organisationId, reportId);
        if (organisation is null || report is null)
        {
            logger.LogWarning("Committed news report {ReportId} not found for the post-commit index.", reportId);
            return new StagedPostCommitResult(Indexed: false, HeroChecked: false);
        }

        var transient = (organisation.Indexing ?? new CatalogueIndexingSource()).ToTransientPodcast(organisation);
        var source = new CatalogueSearchSource(
            transient,
            CatalogueParentKnownEpisodes.ToEpisode(report, transient),
            CatalogueParentKind.NewsOrganisation);
        return await IndexAndHero(source, reportId, cancellationToken);
    }

    private async Task<StagedPostCommitResult> IndexAndHeroNewsShowReport(Guid newsShowId, Guid reportId, CancellationToken cancellationToken)
    {
        var show = await newsShows.GetNewsShow(newsShowId);
        var report = show is null ? null : await newsReports.GetNewsReport(show.NewsOrganisationId, reportId);
        if (show is null || report is null || report.NewsShowId != newsShowId)
        {
            logger.LogWarning("Committed news report {ReportId} under news show {NewsShowId} not found for the post-commit index.", reportId, newsShowId);
            return new StagedPostCommitResult(Indexed: false, HeroChecked: false);
        }

        var transient = (show.Indexing ?? new CatalogueIndexingSource()).ToTransientPodcast(show);
        var source = new CatalogueSearchSource(
            transient,
            CatalogueParentKnownEpisodes.ToEpisode(report, transient),
            CatalogueParentKind.NewsShow,
            SeriesName: show.NewsOrganisationName);
        return await IndexAndHero(source, reportId, cancellationToken);
    }

    private async Task<StagedPostCommitResult> IndexAndHero(CatalogueSearchSource source, Guid playableId, CancellationToken cancellationToken)
    {
        var indexed = await UploadSafely(() => searchUploader.UploadEpisodeAsync(source, cancellationToken), playableId);
        await CatalogueHeroAutoPromotion.PromoteIfEligible(
            heroLogger, heroEpisodePromoter, timeProvider, source.Parent, source.Episode, playableId, EpisodeCreationSource.SubmitUrl);
        return new StagedPostCommitResult(indexed, HeroChecked: true);
    }

    /// <summary>
    /// A failed or throwing upload is logged and reported as not indexed, so the hero step and the commit outcome are
    /// unaffected. Cancellation still propagates.
    /// </summary>
    private async Task<bool> UploadSafely(Func<Task<bool>> upload, Guid itemId)
    {
        try
        {
            if (await upload())
            {
                return true;
            }

            logger.LogWarning("Post-commit search upload did not succeed for committed item {ItemId}.", itemId);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(
                exception,
                "Post-commit search upload failed for committed item {ItemId}; the item stays committed.",
                itemId);
        }

        return false;
    }
}
