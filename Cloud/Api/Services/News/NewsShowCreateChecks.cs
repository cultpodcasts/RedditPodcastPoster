using Api.Models;
using Api.Services.Catalogue;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Services.News;

/// <summary>
/// The read-only checks of creating a news show, shared by the write route (<see cref="NewsShowService"/>) and its
/// look-only preview route (cultpodcasts/Api#501, Api#412 D2), so a preview refuses what the write would refuse.
/// Nothing here writes.
/// </summary>
public static class NewsShowCreateChecks
{
    public static NewsShowCreateResult? Validate(NewsShowCreateCommand? request)
    {
        if (request is null)
        {
            return new NewsShowCreateResult(NewsShowCreateStatus.BadRequest, Error: "Request body is required");
        }

        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            return new NewsShowCreateResult(NewsShowCreateStatus.BadRequest, Error: "News show name is required");
        }

        if (name.Contains('/'))
        {
            return new NewsShowCreateResult(NewsShowCreateStatus.BadRequest, Error: "News show name cannot contain '/'");
        }

        return request.NewsOrganisationId == Guid.Empty
            ? new NewsShowCreateResult(NewsShowCreateStatus.BadRequest, Error: "newsOrganisationId is required")
            : null;
    }

    /// <summary>The owning organisation when the show may be created, else null and the refusal.</summary>
    public static async Task<(NewsOrganisation? Organisation, NewsShowCreateResult? Stop)> Check(
        NewsShowCreateCommand request,
        string name,
        INewsOrganisationRepository newsOrganisationRepository,
        INewsShowRepository newsShowRepository,
        ICatalogueNameRedirectGuard redirectGuard,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var organisation = await newsOrganisationRepository.GetNewsOrganisation(request.NewsOrganisationId);
        if (organisation is null)
        {
            return (null, new NewsShowCreateResult(
                NewsShowCreateStatus.OrganisationNotFound, Error: "News organisation was not found"));
        }

        if (organisation.Removed == true)
        {
            return (null, new NewsShowCreateResult(
                NewsShowCreateStatus.BadRequest, Error: "Cannot create a news show under a removed news organisation"));
        }

        var clashes = await PublisherNameAttachLookup.FindByName(newsShowRepository, name, cancellationToken);
        if (clashes.Count > 0)
        {
            var existing = clashes[0];
            logger.LogWarning("{method}: A news show named '{name}' already exists ('{existingId}').",
                nameof(Check), name, existing.Id);
            return (null, new NewsShowCreateResult(
                NewsShowCreateStatus.Conflict,
                Id: existing.Id,
                Name: existing.Name,
                NewsOrganisationId: existing.NewsOrganisationId,
                NewsOrganisationName: existing.NewsOrganisationName,
                Error: "A news show with this name already exists"));
        }

        // An earlier rename left newsshow/{name} -> {other}: the website would send this show's URLs to the other
        // show. The shared guard (#1788; #1792 moved this site onto it) applies the rename loop guard's read and
        // case rule, and an unreadable store refuses (like a rename, which fails and changes nothing).
        var nameCheck = await redirectGuard.Check(CatalogueRedirectKind.NewsShow, name);
        return nameCheck.Outcome switch
        {
            CatalogueNameRedirectOutcome.Unavailable => (null, new NewsShowCreateResult(
                NewsShowCreateStatus.RedirectCheckUnavailable,
                Error: nameCheck.Message)),
            CatalogueNameRedirectOutcome.Blocked => (null, new NewsShowCreateResult(
                NewsShowCreateStatus.RedirectConflict,
                Error: nameCheck.Message,
                RedirectKey: nameCheck.RedirectKey,
                RedirectTarget: nameCheck.RedirectTarget)),
            _ => (organisation, null)
        };
    }
}
