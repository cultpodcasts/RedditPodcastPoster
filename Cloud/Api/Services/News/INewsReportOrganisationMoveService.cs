using Api.Models;

namespace Api.Services.News;

public interface INewsReportOrganisationMoveService
{
    /// <summary>The ids a move would refuse; writes nothing.</summary>
    Task<(IReadOnlyList<Guid> NotFound, IReadOnlyList<Guid> Conflicts)> CheckAsync(
        Guid sourceId,
        Guid targetId,
        IReadOnlyList<Guid> reportIds,
        CancellationToken cancellationToken);

    Task<NewsReportOrganisationMoveResult> MoveAsync(
        NewsReportOrganisationMoveCommand command,
        CancellationToken cancellationToken);
}
