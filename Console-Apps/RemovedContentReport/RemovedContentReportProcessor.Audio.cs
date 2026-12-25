using RedditPodcastPoster.EpisodeLookup;
using RedditPodcastPoster.EpisodeLookup.Existence;
using RemovedContentReport.Detection;

namespace RemovedContentReport;

/// <summary>Asks Spotify and Apple whether held episode ids still exist (#1935). Opt-in and capped.</summary>
public partial class RemovedContentReportProcessor
{
    private const int MaxFailuresInARow = 3;

    private sealed record AudioChecks(
        IReadOnlyDictionary<Guid, ServiceState> Spotify,
        IReadOnlyDictionary<Guid, ServiceState> Apple,
        int SpotifyRequests,
        int AppleRequests,
        string? SpotifyStopped,
        string? AppleStopped);

    private async Task<AudioChecks> CheckAudio(
        IReadOnlyList<CheckedItem> items,
        RemovedContentReportRequest request,
        YouTubeStatusReadResult statuses,
        CancellationToken cancellationToken)
    {
        // An item with a playable YouTube upload is already available: asking further cannot change its verdict.
        var candidates = items
            .Where(item => !item.YouTubeIds.Any(id =>
                statuses.ByVideoId.TryGetValue(id, out var s) && s.State == YouTubeUploadState.Available))
            .OrderByDescending(item => item.ReleasedUtc)
            .ToArray();

        var spotify = await CheckPlatform(
            CataloguePlatforms.Spotify,
            candidates.Where(x => x.SpotifyId is not null).Select(x => (x.Id, x.SpotifyId!)),
            request.CheckSpotify ? request.MaxSpotifyChecks : 0,
            cancellationToken);
        var apple = await CheckPlatform(
            CataloguePlatforms.Apple,
            candidates.Where(x => x.AppleId is not null).Select(x => (x.Id, x.AppleId!.Value.ToString())),
            request.CheckApple ? request.MaxAppleChecks : 0,
            cancellationToken);
        return new AudioChecks(
            spotify.States, apple.States, spotify.Requests, apple.Requests, spotify.Stopped, apple.Stopped);
    }

    private async Task<(IReadOnlyDictionary<Guid, ServiceState> States, int Requests, string? Stopped)> CheckPlatform(
        string platform,
        IEnumerable<(Guid ItemId, string EpisodeId)> held,
        int maxRequests,
        CancellationToken cancellationToken)
    {
        var states = new Dictionary<Guid, ServiceState>();
        var requests = 0;
        var failuresInARow = 0;
        string? stopped = null;
        foreach (var (itemId, episodeId) in held)
        {
            if (requests >= maxRequests || failuresInARow >= MaxFailuresInARow)
            {
                break;
            }

            var result = await existenceCheck.Check(platform, episodeId, cancellationToken);
            requests++;
            states[itemId] = result.State switch
            {
                CatalogueExistence.Found => ServiceState.Present,
                CatalogueExistence.NotFound => ServiceState.Missing,
                _ => ServiceState.Error
            };
            if (result.State == CatalogueExistence.RateLimited)
            {
                stopped = "RATE LIMITED";
            }
            else if (result.State == CatalogueExistence.Error && failuresInARow + 1 >= MaxFailuresInARow)
            {
                stopped = $"{MaxFailuresInARow} FAILURES IN A ROW";
            }

            failuresInARow = result.State switch
            {
                CatalogueExistence.RateLimited => MaxFailuresInARow,
                CatalogueExistence.Error => failuresInARow + 1,
                _ => 0
            };
        }

        return (states, requests, stopped);
    }
}
