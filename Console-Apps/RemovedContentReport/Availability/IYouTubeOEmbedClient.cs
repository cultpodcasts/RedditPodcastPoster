namespace RemovedContentReport.Availability;

/// <summary>Asks YouTube's public oEmbed endpoint about one video. No API key and no quota.</summary>
public interface IYouTubeOEmbedClient
{
    /// <returns>The HTTP status, or null when no answer came back.</returns>
    Task<int?> GetStatusAsync(string videoId, CancellationToken cancellationToken);
}
