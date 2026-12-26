using Microsoft.Azure.Functions.Worker.Http;
using Api.Models;

namespace Api.Handlers.Films;

public interface IGetFilmCandidatesHandler
{
    Task<HttpResponseData> Handle(IHandlerContext ctx, FilmCandidatesQuery query, CancellationToken c);
}
