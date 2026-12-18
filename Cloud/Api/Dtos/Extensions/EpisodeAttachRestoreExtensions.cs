using Api.Models;

namespace Api.Dtos.Extensions;

public static class EpisodeAttachRestoreExtensions
{
    public static Models.EpisodeAttachRestoreRequest? ToModel(this EpisodeAttachRestoreRequest? request)
    {
        if (request is null || request.TargetId == Guid.Empty || request.Episode is not { ValueKind: System.Text.Json.JsonValueKind.Object } episode)
        {
            return null;
        }

        if (!Enum.TryParse<EpisodeAttachKind>(request.AttachKind, ignoreCase: true, out var attachKind) ||
            !Enum.IsDefined(attachKind) ||
            !Enum.TryParse<EpisodeAttachTargetKind>(request.TargetKind, ignoreCase: true, out var targetKind) ||
            !Enum.IsDefined(targetKind))
        {
            return null;
        }

        var valid = attachKind switch
        {
            EpisodeAttachKind.YouTubeAlternate => targetKind is not EpisodeAttachTargetKind.TvShow,
            EpisodeAttachKind.FilmTrailer => targetKind == EpisodeAttachTargetKind.Film,
            EpisodeAttachKind.TvShowTrailer => targetKind == EpisodeAttachTargetKind.TvShow,
            _ => false
        };
        return valid ? new Models.EpisodeAttachRestoreRequest(attachKind, targetKind, request.TargetId, episode) : null;
    }

    public static EpisodeAttachRestoreResponse ToDto(this EpisodeAttachRestoreResult result) =>
        new()
        {
            EpisodeId = result.EpisodeId,
            TargetId = result.TargetId,
            Name = result.Name,
            Error = result.Error,
            Reason = result.Reason == EpisodeAttachRestoreReason.None ? null : result.Reason.ToString(),
            FailureIndexing = result.FailureIndexing,
            TargetReverted = result.TargetReverted,
            UnrevertedTargetLinks = result.UnrevertedTargetLinks ?? [],
            UnrevertedTargetSubjects = result.UnrevertedTargetSubjects ?? []
        };
}
