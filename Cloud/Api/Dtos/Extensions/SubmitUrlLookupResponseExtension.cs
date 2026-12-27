using Api.Services.SubmitUrl;
using RedditPodcastPoster.UrlSubmission.Models;

namespace Api.Dtos.Extensions;

public static class SubmitUrlLookupResponseExtension
{
    public static SubmitUrlLookupResponse ToDto(
        this UrlMembershipLookupResult result,
        SubmitUrlLookupAnnotations annotations = default) =>
        new()
        {
            Known = result.Known,
            Kind = result.Kind,
            PodcastId = result.PodcastId,
            PodcastName = result.PodcastName,
            Ambiguous = result.Ambiguous,
            PodcastIds = result.PodcastIds,
            Service = result.Service,
            ContentKind = result.ContentKind,
            ParentName = result.ParentName,
            Rejected = result.Rejected,
            Message = result.RejectionMessage,
            Staged = annotations.Staged,
            Owner = annotations.Owner
        };
}
