namespace RemovedContentReport.Availability;

public sealed class YouTubeOEmbedClient(HttpClient httpClient) : IYouTubeOEmbedClient
{
    public async Task<int?> GetStatusAsync(string videoId, CancellationToken cancellationToken)
    {
        var watch = Uri.EscapeDataString($"https://www.youtube.com/watch?v={videoId}");
        try
        {
            using var response = await httpClient.GetAsync(
                $"https://www.youtube.com/oembed?url={watch}&format=json",
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            return (int)response.StatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException ||
                                   ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
