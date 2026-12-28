using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Exceptions;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;

namespace RedditPodcastPoster.UrlSubmission.Staging;

public sealed partial class StagedSubmissionService
{
    private const string UnreadableMessage = "This link's details could not be read.";

    public async Task<PromotePreview> PreviewPromoted(
        Uri url,
        StagedSubmissionSubmitter submitter,
        IndexingContext indexingContext,
        SubmitOptions submitOptions,
        CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled)
        {
            return new PromotePreview(PromotePreviewOutcome.Unknown, false, Message: "Staging is switched off.");
        }

        // Not even a file key claim for a show the catalogue does not hold.
        submitOptions = submitOptions with { Preview = true };
        var trace = new PromoteTrace();
        StageOutcome? outcome = null;
        Exception? failure = null;
        string? message = null;
        try
        {
            outcome = await StageCore(url, [url], StagedSubmissionSource.SignedOutQueue, null, submitter,
                indexingContext, submitOptions, cancellationToken, trace);
            message = outcome.RejectionMessage;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is AmbiguousPodcastNameException or AmbiguousParentNameException)
        {
            failure = ex;
            message = "More than one parent has this link's name. Submit it as a curator and choose one.";
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        return await Describe(url, trace, outcome, message, failure, cancellationToken);
    }

    private async Task<PromotePreview> Describe(
        Uri url,
        PromoteTrace trace,
        StageOutcome? outcome,
        string? message,
        Exception? failure,
        CancellationToken cancellationToken)
    {
        var categorised = trace.Categorised;
        var planned = trace.Planned;
        var stored = categorised?.MatchingEpisode ?? planned?.Episode;
        var item = categorised?.ResolvedNonPodcastServiceItem;
        var youTube = categorised?.ResolvedYouTubeItem;
        var spotify = categorised?.ResolvedSpotifyItem;
        var apple = categorised?.ResolvedAppleItem;
        var scraped = trace.WouldStage?.Scraped ?? trace.Existing?.Scraped;

        var title = FirstText(item?.Title, youTube?.EpisodeTitle, spotify?.EpisodeTitle, apple?.EpisodeTitle,
            scraped?.Title, stored?.Title);
        var thumbnail = item?.Image ?? youTube?.Image ?? spotify?.Image ?? apple?.Image ?? ImageOf(stored);

        var inCatalogue = trace.Stored
                          || categorised?.MatchingEpisode != null
                          || outcome?.Kind == StageOutcomeKind.AlreadyInCatalogue;
        var owner = trace.Route?.Podcast?.Name ?? trace.Route?.Parent?.Parent.Name ?? categorised?.MatchingPodcast?.Name;
        UrlMembershipLookupResult? membership = null;
        if (inCatalogue && owner == null)
        {
            try
            {
                membership = await urlMembershipLookup.Lookup(url, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failure ??= ex;
            }
        }

        var parentName = owner ?? membership?.ParentName ?? membership?.PodcastName;
        var publisher = FirstText(parentName, item?.ShowName, youTube?.ShowName, spotify?.ShowName, apple?.ShowName,
            item?.Publisher, youTube?.Publisher, spotify?.Publisher, apple?.Publisher,
            trace.WouldStage?.ProposedParent?.Name);

        var previewOutcome = trace.Existing != null
            ? PromotePreviewOutcome.AlreadyAwaitingReview
            : inCatalogue
                ? PromotePreviewOutcome.AlreadyInCatalogue
                : outcome?.Kind switch
                {
                    StageOutcomeKind.Staged => PromotePreviewOutcome.NewItem,
                    StageOutcomeKind.Rejected => PromotePreviewOutcome.Rejected,
                    _ => PromotePreviewOutcome.Unknown
                };

        var readable = title != null;
        var answers = new List<string>();
        if (previewOutcome == PromotePreviewOutcome.NewItem)
        {
            if (planned?.LanguageHold != null)
            {
                answers.Add("language");
            }

            if (planned?.IdentityHold != null)
            {
                answers.Add("identity");
            }
        }

        return new PromotePreview(
            previewOutcome,
            readable,
            title,
            publisher,
            thumbnail,
            planned?.ContentKind ?? trace.WouldStage?.Guess?.Kind.ToString() ?? membership?.ContentKind,
            previewOutcome == PromotePreviewOutcome.AlreadyInCatalogue
                ? new PromotePreviewItem(stored?.Id ?? planned?.PlayableId, stored?.Title ?? title, parentName)
                : null,
            previewOutcome == PromotePreviewOutcome.AlreadyInCatalogue
            && planned?.EpisodeResult == SubmitResultState.Enriched,
            previewOutcome == PromotePreviewOutcome.NewItem ? trace.WouldStage?.ProposedParent : null,
            trace.Existing?.Id,
            answers,
            // A refusal keeps its own reason; otherwise an unreadable link says so.
            message ?? (readable ? null : UnreadableMessage),
            failure);
    }

    private static string? FirstText(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static Uri? ImageOf(Episode? episode) =>
        episode != null && EpisodeServicePresence.ToEpisodeImages(episode) is { } images
            ? images.YouTube ?? images.Spotify ?? images.Apple ?? images.Other
            : null;

    /// <summary>What a promote saw on its way, collected only for a preview, which then writes nothing.</summary>
    private sealed class PromoteTrace
    {
        public StagedSubmission? Existing { get; set; }
        public bool Stored { get; set; }
        public EpisodeUrlRoute? Route { get; set; }
        public CategorisedItem? Categorised { get; set; }
        public SubmitResult? Planned { get; set; }
        public StagedSubmission? WouldStage { get; set; }
    }
}
