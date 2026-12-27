using Api.Models;

namespace Api.Dtos.Extensions;

public static class EpisodeMergeExtensions
{
    public static Models.EpisodeMergeRequest ToModel(this EpisodeMergeRequest? request) => new()
    {
        SourceEpisodeIds = request?.SourceEpisodeIds is { Length: > 0 } ids
            ? ids.Where(id => id != Guid.Empty).Distinct().ToArray()
            : []
    };

    public static EpisodeMergeResponse ToDto(this EpisodeMergeResult result) =>
        new()
        {
            TargetEpisodeId = result.TargetEpisodeId,
            MergedSourceEpisodeIds = result.MergedSourceEpisodeIds?.ToArray(),
            Error = result.Error,
            FailureIndexing = result.FailureIndexing
        };
}
