using Api.Models;
using Api.Services.Episodes;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.Text.HashTags;

namespace Api.Services.Catalogue;

/// <summary>
/// Applies the curator publisher fields shared by news organisations, TV shows and films.
/// Same null / empty rules as <c>PodcastChangeApplier</c>: null = unchanged, "" clears a string, [] clears a list.
/// </summary>
public static class PublisherChangeApplier
{
    public static void Apply(Publisher publisher, PublisherFieldsChange change)
    {
        if (change.PublisherName != null)
        {
            publisher.PublisherName = change.PublisherName.Trim();
        }

        if (change.Description != null)
        {
            publisher.Description = change.Description;
        }

        if (change.Removed != null)
        {
            // Same as PodcastChangeApplier: the flag only. Services run the cascade (children / search documents).
            publisher.Removed = change.Removed.Value;
        }

        if (change.IndexRemoved != null)
        {
            publisher.IndexRemoved = change.IndexRemoved.Value ? true : null;
        }

        if (change.Language != null)
        {
            publisher.Language = EpisodeChangeApplier.NormaliseEpisodeLanguage(change.Language);
        }

        if (change.TwitterHandle != null)
        {
            publisher.TwitterHandle = SocialHandle.Normalise(change.TwitterHandle, SocialNetwork.Twitter) ?? string.Empty;
        }

        if (change.BlueskyHandle != null)
        {
            var bluesky = SocialHandle.Normalise(change.BlueskyHandle, SocialNetwork.Bluesky);
            publisher.BlueskyHandle = string.IsNullOrEmpty(bluesky) ? null : bluesky;
        }

        if (change.HashTag != null)
        {
            publisher.HashTag = PlayableChangeApplier.NormaliseHashTag(change.HashTag);
        }

        if (change.EnrichmentHashTags != null)
        {
            publisher.EnrichmentHashTags = change.EnrichmentHashTags.Length == 0
                ? null
                : HashtagText.FilterPermittedEnrichmentHashTags(change.EnrichmentHashTags);
        }

        if (change.SearchTerms != null)
        {
            publisher.SearchTerms = PlayableChangeApplier.NormaliseSearchTerms(change.SearchTerms);
        }

        if (change.KnownTerms != null)
        {
            publisher.KnownTerms = change.KnownTerms.Length > 0 ? change.KnownTerms : null;
        }

        if (change.DefaultSubject != null)
        {
            publisher.DefaultSubject = change.DefaultSubject == string.Empty ? null : change.DefaultSubject;
        }

        if (change.IgnoredSubjects != null)
        {
            publisher.IgnoredSubjects = change.IgnoredSubjects;
        }

        if (change.IgnoredAssociatedSubjects != null)
        {
            publisher.IgnoredAssociatedSubjects = change.IgnoredAssociatedSubjects;
        }
    }
}
