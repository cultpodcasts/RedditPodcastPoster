using Api.Models;

namespace Api.Dtos.Extensions;

public static class EpisodePodcastMoveExtensions
{
    public static Models.EpisodePodcastMoveRequest ToModel(this EpisodePodcastMoveRequest? request) => new()
    {
        TargetPodcastId = request?.TargetPodcastId,
        TargetPodcastName = request?.TargetPodcastName
    };

    public static EpisodePodcastMoveResponse ToDto(this EpisodePodcastMoveResult result) =>
        new()
        {
            TargetPodcastId = result.TargetPodcastId,
            TargetPodcastName = result.TargetPodcastName,
            EpisodeId = result.EpisodeId,
            SitePath = result.SitePath,
            Error = result.Error,
            FailureIndexing = result.FailureIndexing
        };
}
