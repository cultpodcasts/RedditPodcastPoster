using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;
using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.ContentPublisher.Configuration;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Models.LateUploads;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Tests.BusinessRules;

/// <summary>#2308: the admin menu badge for held late uploads.</summary>
public class LateUploadBadgeRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<PutObjectRequest> _puts = [];
    private readonly List<LateUploadHold> _holds = [];

    public LateUploadBadgeRules()
    {
        _mocker.Use(Options.Create(new ContentOptions
        {
            BucketName = _fixture.Create<string>(), HomepageKey = "h", PreProcessedHomepageKey = "p",
            SubjectsKey = "s", PeopleKey = "pe", FlairsKey = "f", LanguagesKey = "l", DiscoveryInfoKey = "d",
            SearchSuggestionsKey = "ss"
        }));
        _mocker.GetMock<TimeProvider>().Setup(x => x.GetUtcNow()).Returns(DateTimeOffset.UtcNow);
        _mocker.GetMock<IAmazonS3>()
            .Setup(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()))
            .Callback((PutObjectRequest r, CancellationToken _) => _puts.Add(r))
            .ReturnsAsync(new PutObjectResponse());
        _mocker.GetMock<ILateUploadHoldStore>()
            .Setup(x => x.ListUndecided(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _holds.ToArray());
    }

    [Fact(DisplayName =
        "The late-upload badge counts uploads with no choice as open, and supervised choices per hashed submitter and supervisors.")]
    public async Task counts_open_and_awaiting()
    {
        // Arrange
        var submitter = _fixture.Create<string>();
        var supervisor = _fixture.Create<string>();
        _holds.Add(new LateUploadHold());
        _holds.Add(new LateUploadHold { State = LateUploadHoldState.Applying });
        _holds.Add(new LateUploadHold
        {
            State = LateUploadHoldState.AwaitingApproval,
            Proposal = new LateUploadProposal { SubmitterSubject = submitter, SupervisorSubjects = [supervisor] }
        });

        // Act
        await _mocker.CreateInstance<DiscoveryBadgePublisher>()
            .PublishLateUploads(_mocker.Get<ILateUploadHoldStore>());

        // Assert
        var put = _puts.Should().ContainSingle().Subject;
        put.Key.Should().Be("late-upload-badges");
        var root = JsonDocument.Parse(put.ContentBody).RootElement;
        root.GetProperty("open").GetInt32().Should().Be(2);
        var entry = root.GetProperty("awaiting").EnumerateArray().Should().ContainSingle().Subject;
        entry.GetProperty("submitter").GetString().Should().Be(DiscoveryBadgePublisher.HashSubject(submitter));
        entry.GetProperty("count").GetInt32().Should().Be(1);
        put.ContentBody.Should().NotContain(submitter).And.NotContain(supervisor);
    }

    [Theory(DisplayName = "Every late-upload write that takes effect republishes the badge; a lost replace does not.")]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public async Task writes_republish(bool replaced, int publishes)
    {
        // Arrange
        var hold = new LateUploadHold();
        _mocker.GetMock<ILateUploadHoldStore>()
            .Setup(x => x.TryReplace(hold, It.IsAny<CancellationToken>()))
            .ReturnsAsync(replaced);
        var publisher = _mocker.GetMock<IDiscoveryBadgePublisher>();
        var sut = _mocker.CreateInstance<BadgePublishingLateUploadHoldStore>();

        // Act
        await sut.Save(hold);
        await sut.TryReplace(hold);

        // Assert
        publisher.Verify(x => x.PublishLateUploads(It.IsAny<ILateUploadHoldStore>()), Times.Exactly(publishes));
    }
}
