using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Planning;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Submitters;

namespace RedditPodcastPoster.UrlSubmission.Staging;

/// <summary>
/// Writes one staged commit (S7). A new TV show or news organisation parent is created through
/// <see cref="ICatalogueParentFromOwnerCreator"/> under its pre-allocated id (R2), then its child is filed under it.
/// Everything else is a submit plan (<see cref="SubmitOptions.PlanOnly"/>) whose ids are rewritten onto the
/// pre-allocated ids by <see cref="StagedSubmissionPlanIds"/> and committed by <see cref="SubmitPlanCommitter"/>.
/// A new parent of kind Podcast is the one plan route that creates a podcast; R2 never does.
/// </summary>
public sealed class StagedSubmissionCommitWriter(
    IUrlSubmitter urlSubmitter,
    ICatalogueParentFromOwnerCreator parentFromOwnerCreator,
    IPodcastRepository podcasts,
    IEpisodeRepository episodes,
    IFilmRepository films,
    ITvShowRepository tvShows,
    ITvShowEpisodeRepository tvShowEpisodes,
    INewsOrganisationRepository newsOrganisations,
    INewsReportRepository newsReports,
    IFileKeyAllocator fileKeyAllocator,
    ICatalogueIdentityEnricher identityEnricher) : IStagedSubmissionCommitWriter
{
    public async Task<StagedCommitWriteResult> Write(
        StagedCommitWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var parentKind = request.Decision.ParentKind;
        if (request.NewParent && parentKind is StagedSubmissionParentKind.TvShow or StagedSubmissionParentKind.NewsOrganisation)
        {
            return await WriteUnderNewCatalogueParent(request, cancellationToken);
        }

        return await WritePlan(request, cancellationToken);
    }

    /// <summary>R2: the owner's new TV show or news organisation first (stable id), then its child.</summary>
    private async Task<StagedCommitWriteResult> WriteUnderNewCatalogueParent(
        StagedCommitWriteRequest request,
        CancellationToken cancellationToken)
    {
        var parentKind = request.Decision.ParentKind == StagedSubmissionParentKind.TvShow
            ? CatalogueParentKind.TvShow
            : CatalogueParentKind.NewsOrganisation;
        var created = await parentFromOwnerCreator.Create(
            new CreateParentFromOwnerRequest(
                request.Url,
                parentKind,
                request.NewParentName,
                ParentId: request.ParentId,
                ChildTitle: request.ChildTitle,
                ChildDescription: request.ChildDescription),
            request.IndexingContext,
            new SubmitOptions(
                null,
                MatchOtherServices: true,
                LanguageChoice: CatalogueLanguageChoices.Parse(request.Decision.Language),
                EnforceLanguageGate: true),
            cancellationToken);

        if (created.LanguageHold != null)
        {
            return StagedCommitWriteResult.Rejected("A language decision is still required for the new parent.");
        }

        if (created.RedirectRefusal is { } refusal)
        {
            // #1792: nothing was written (the guard runs before the parent's file key and save), so the lease reverts.
            return StagedCommitWriteResult.Rejected(refusal.Message);
        }

        if (!created.Succeeded)
        {
            return StagedCommitWriteResult.Rejected($"The new {parentKind} could not be created: {created.Outcome}.");
        }

        // The parent exists now (created, or an earlier attempt under the same id), so the child files under it.
        // Every failure from here on keeps the lease: the parent is already written.
        var child = await WritePlan(request with { NewParent = false }, cancellationToken);
        return child.Outcome == StagedCommitWriteOutcome.Written
            ? StagedCommitWriteResult.Written(parentCreated: true)
            : child with { ParentCreated = true };
    }

    private async Task<StagedCommitWriteResult> WritePlan(
        StagedCommitWriteRequest request,
        CancellationToken cancellationToken)
    {
        var decision = request.Decision;
        var isEpisode = decision.Kind == ContentKind.Episode;
        var parentTarget = request.ParentId is { } parentId
            && !request.NewParent
            && decision.Kind != ContentKind.Film
            && decision.ParentKind != StagedSubmissionParentKind.Podcast
            ? new CatalogueParentTarget(ToCatalogueKind(decision.ParentKind!.Value), parentId)
            : null;

        var planned = await urlSubmitter.Submit(
            request.Url,
            request.IndexingContext,
            new SubmitOptions(
                PodcastId: isEpisode && !request.NewParent ? request.ParentId : null,
                MatchOtherServices: true,
                CreatePodcast: isEpisode && request.NewParent,
                Parent: parentTarget,
                EnforceLanguageGate: true,
                LanguageChoice: CatalogueLanguageChoices.Parse(decision.Language),
                IdentityChoice: CatalogueIdentityChoices.Parse(decision.Identity),
                SelectedIdentityKey: decision.SelectedIdentityKey,
                PlanOnly: true));

        if (planned.Rejected)
        {
            return StagedCommitWriteResult.Rejected(planned.RejectionMessage);
        }

        if (planned.LanguageHold != null || planned.IdentityHold != null)
        {
            return StagedCommitWriteResult.Rejected("A language or identity decision is still required.");
        }

        if (planned.PodcastResult == SubmitResultState.PodcastRemoved)
        {
            return StagedCommitWriteResult.Rejected("The podcast is removed.");
        }

        if (planned.EpisodeResult is SubmitResultState.Enriched or SubmitResultState.EpisodeAlreadyExists)
        {
            // The URL already has a stored item the submit would enrich rather than create: a duplicate, not a new child.
            var existingId = planned.Episode?.Id ?? planned.PlayableId;
            return existingId is { } found
                ? StagedCommitWriteResult.Exists(found)
                : StagedCommitWriteResult.Rejected("The URL already exists in the catalogue.");
        }

        if (planned.Plan is not { IsEmpty: false } plan)
        {
            return StagedCommitWriteResult.Rejected("Nothing new to commit for this URL.");
        }

        var parentCreated = request.NewParent && plan.Writes.Any(write => write is SubmitPlanSavePodcast);
        var rewritten = StagedSubmissionPlanIds.Apply(plan, request);
        await NewCommitter().Commit(rewritten);
        return StagedCommitWriteResult.Written(parentCreated);
    }

    private SubmitPlanCommitter NewCommitter() => new(
        podcasts: podcasts,
        episodes: episodes,
        films: films,
        tvShows: tvShows,
        tvShowEpisodes: tvShowEpisodes,
        newsOrganisations: newsOrganisations,
        newsReports: newsReports,
        fileKeyAllocator: fileKeyAllocator,
        identityEnricher: identityEnricher);

    private static CatalogueParentKind ToCatalogueKind(StagedSubmissionParentKind kind) => kind switch
    {
        StagedSubmissionParentKind.TvShow => CatalogueParentKind.TvShow,
        StagedSubmissionParentKind.NewsOrganisation => CatalogueParentKind.NewsOrganisation,
        _ => CatalogueParentKind.NewsShow
    };
}
