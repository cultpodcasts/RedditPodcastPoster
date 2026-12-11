using Api.Models;

namespace Api.Services.TvShows;

public interface ITvShowService
{
    Task<TvShowGetResult> GetAsync(string identifier, CancellationToken cancellationToken);

    /// <summary>The TV shows that belong to a news organisation (their belongs-to-news-org facet), by name (#1414).</summary>
    Task<TvShowListResult> ListByNewsOrganisationAsync(Guid newsOrganisationId, CancellationToken cancellationToken);

    Task<TvShowUpdateResult> UpdateAsync(
        TvShowChangeRequestWrapper request,
        CancellationToken cancellationToken);
}
