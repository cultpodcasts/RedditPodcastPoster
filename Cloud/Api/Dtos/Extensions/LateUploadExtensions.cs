using Api.Models;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.LateUploads;
using RedditPodcastPoster.Models.Podcasts;

namespace Api.Dtos.Extensions;

public static class LateUploadExtensions
{
    public static LateUploadsResponse ToDto(this IReadOnlyList<LateUploadView> views) => new()
    {
        Count = views.Count,
        Uploads = views.Select(ToDto).ToArray()
    };

    /// <summary>
    /// Null for a number that is no choice (the JSON converter accepts any integer), so it is refused as missing.
    /// </summary>
    public static LateUploadChoice? ToModel(this LateUploadChoiceDto choice) => choice switch
    {
        LateUploadChoiceDto.SameEpisode => LateUploadChoice.SameEpisode,
        LateUploadChoiceDto.NewEpisode => LateUploadChoice.NewEpisode,
        LateUploadChoiceDto.DoNotAdd => LateUploadChoice.DoNotAdd,
        _ => null
    };

    private static LateUploadChoiceDto ToDto(this LateUploadChoice choice) => choice switch
    {
        LateUploadChoice.SameEpisode => LateUploadChoiceDto.SameEpisode,
        LateUploadChoice.NewEpisode => LateUploadChoiceDto.NewEpisode,
        LateUploadChoice.DoNotAdd => LateUploadChoiceDto.DoNotAdd,
        _ => throw new ArgumentOutOfRangeException(nameof(choice), choice, null)
    };

    private static LateUploadDto ToDto(LateUploadView view)
    {
        var hold = view.Hold;
        var upload = hold.Upload;
        return new LateUploadDto
        {
            Id = hold.Id,
            PodcastId = hold.PodcastId,
            PodcastName = upload.PodcastName ?? string.Empty,
            CreatedUtc = hold.CreatedUtc,
            State = hold.State switch
            {
                LateUploadHoldState.Open => LateUploadStateDto.Open,
                LateUploadHoldState.AwaitingApproval => LateUploadStateDto.AwaitingApproval,
                LateUploadHoldState.Applying => LateUploadStateDto.Applying,
                _ => throw new InvalidOperationException($"A {hold.State} upload is not listed.")
            },
            Title = upload.Title,
            Description = upload.Description,
            Release = upload.ReleaseUtc,
            Length = upload.Length,
            YouTubeUrl = EpisodeServicePresence.TryGetUrl(upload, ServiceKeys.YouTube),
            SpotifyUrl = EpisodeServicePresence.TryGetUrl(upload, ServiceKeys.Spotify),
            AppleUrl = EpisodeServicePresence.TryGetUrl(upload, ServiceKeys.Apple),
            ImageUrl = EpisodeServicePresence.CoalescedImage(upload),
            Candidates = hold.Candidates.Select(x => new LateUploadCandidateDto
            {
                EpisodeId = x.EpisodeId,
                Title = x.Title,
                Release = x.Release,
                Length = x.Length,
                Clues = x.Clues.ToArray()
            }).ToArray(),
            Pending = hold switch
            {
                { Decision: { } decision } => new LateUploadPendingChoiceDto
                {
                    Choice = decision.Choice.ToDto(), EpisodeId = decision.EpisodeId, AtUtc = decision.DecidedUtc
                },
                { Proposal: { } proposal } => new LateUploadPendingChoiceDto
                {
                    Choice = proposal.Choice.ToDto(), EpisodeId = proposal.EpisodeId, AtUtc = proposal.ProposedUtc
                },
                _ => null
            },
            CanDecide = view.CanDecide
        };
    }
}
