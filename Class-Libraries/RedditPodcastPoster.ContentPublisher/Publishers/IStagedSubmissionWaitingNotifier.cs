using RedditPodcastPoster.Models.StagedSubmissions;

namespace RedditPodcastPoster.ContentPublisher.Publishers;

/// <summary>Told once when a staged submission is first saved (#2331). Must not throw.</summary>
public interface IStagedSubmissionWaitingNotifier
{
    Task NewItem(StagedSubmission submission);
}
