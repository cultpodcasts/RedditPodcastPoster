using FluentAssertions;
using Google.Apis.YouTube.v3.Data;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RemovedContentReport.Detection;
using Xunit;

namespace RemovedContentReport.Tests.BusinessRules;

public class YouTubeUploadStateMapperRules
{
    private readonly DomainTestFixture _fixture = new();

    private static Video WithStatus(string? privacy, string? upload, string? rejection = null) =>
        new()
        {
            Status = new VideoStatus
            {
                PrivacyStatus = privacy,
                UploadStatus = upload,
                RejectionReason = rejection
            }
        };

    [Fact(DisplayName =
        "A video id that videos.list did not return maps to NotReturned, because that is how the API reports " +
        "a deleted or private video to an API key.")]
    public void missing_video_maps_to_not_returned()
    {
        // Arrange
        var id = _fixture.CreateYouTubeId();

        // Act
        var signal = YouTubeUploadStateMapper.FromVideo(id, null);

        // Assert
        signal.VideoId.Should().Be(id);
        signal.State.Should().Be(YouTubeUploadState.NotReturned);
    }

    [Theory(DisplayName =
        "A returned public or unlisted processed video maps to Available, because it can still be played.")]
    [InlineData("public", "processed")]
    [InlineData("unlisted", "processed")]
    [InlineData("public", "uploaded")]
    public void public_or_unlisted_video_is_available(string privacy, string upload)
    {
        // Arrange
        var video = WithStatus(privacy, upload);

        // Act
        var signal = YouTubeUploadStateMapper.FromVideo(_fixture.CreateYouTubeId(), video);

        // Assert
        signal.State.Should().Be(YouTubeUploadState.Available);
    }

    [Fact(DisplayName =
        "A returned video with no status part is Available, because presence in the response is all that is known.")]
    public void returned_video_without_status_is_available()
    {
        // Arrange
        var video = new Video();

        // Act
        var signal = YouTubeUploadStateMapper.FromVideo(_fixture.CreateYouTubeId(), video);

        // Assert
        signal.State.Should().Be(YouTubeUploadState.Available);
    }

    [Fact(DisplayName =
        "A private video maps to Private and a deleted upload to Deleted, so the report can tell them apart.")]
    public void private_and_deleted_map_to_their_own_states()
    {
        // Arrange
        var privateVideo = WithStatus("private", "processed");
        var deletedVideo = WithStatus("public", "deleted");

        // Act
        var priv = YouTubeUploadStateMapper.FromVideo(_fixture.CreateYouTubeId(), privateVideo);
        var deleted = YouTubeUploadStateMapper.FromVideo(_fixture.CreateYouTubeId(), deletedVideo);

        // Assert
        priv.State.Should().Be(YouTubeUploadState.Private);
        deleted.State.Should().Be(YouTubeUploadState.Deleted);
    }

    [Fact(DisplayName =
        "A rejected upload maps to Rejected and keeps YouTube's rejection reason as evidence.")]
    public void rejected_upload_keeps_its_reason()
    {
        // Arrange
        var video = WithStatus("public", "rejected", "copyright");

        // Act
        var signal = YouTubeUploadStateMapper.FromVideo(_fixture.CreateYouTubeId(), video);

        // Assert
        signal.State.Should().Be(YouTubeUploadState.Rejected);
        signal.Detail.Should().Contain("copyright");
    }
}
