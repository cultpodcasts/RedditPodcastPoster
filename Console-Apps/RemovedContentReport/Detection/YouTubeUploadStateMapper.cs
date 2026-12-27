using Google.Apis.YouTube.v3.Data;

namespace RemovedContentReport.Detection;

/// <summary>Maps one <c>videos.list</c> answer (part <c>status</c>) to an upload signal.</summary>
public static class YouTubeUploadStateMapper
{
    /// <param name="videoId">The id asked for.</param>
    /// <param name="video">The matching item in the response, or null when the response had none.</param>
    public static YouTubeUploadSignal FromVideo(string videoId, Video? video)
    {
        if (video is null)
        {
            return new YouTubeUploadSignal(videoId, YouTubeUploadState.NotReturned);
        }

        var status = video.Status;
        var upload = status?.UploadStatus;
        if (string.Equals(upload, "deleted", StringComparison.OrdinalIgnoreCase))
        {
            return new YouTubeUploadSignal(videoId, YouTubeUploadState.Deleted, "uploadStatus=deleted");
        }

        if (string.Equals(upload, "rejected", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(upload, "failed", StringComparison.OrdinalIgnoreCase))
        {
            var reason = string.IsNullOrWhiteSpace(status?.RejectionReason)
                ? string.Empty
                : $", rejectionReason={status.RejectionReason}";
            return new YouTubeUploadSignal(videoId, YouTubeUploadState.Rejected, $"uploadStatus={upload}{reason}");
        }

        if (string.Equals(status?.PrivacyStatus, "private", StringComparison.OrdinalIgnoreCase))
        {
            return new YouTubeUploadSignal(videoId, YouTubeUploadState.Private, "privacyStatus=private");
        }

        return new YouTubeUploadSignal(videoId, YouTubeUploadState.Available);
    }
}
