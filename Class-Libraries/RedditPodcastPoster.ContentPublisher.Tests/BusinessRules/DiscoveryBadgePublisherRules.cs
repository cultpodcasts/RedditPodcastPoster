using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;
using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.ContentPublisher.Configuration;
using RedditPodcastPoster.ContentPublisher.Extensions;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Tests.BusinessRules;

public class DiscoveryBadgePublisherRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<PutObjectRequest> _puts = [];
    private readonly Dictionary<DiscoverySubmissionStatus, List<DiscoverySubmission>> _queue = [];
    private readonly List<DiscoveryIdentityHold> _holds = [];
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

    public DiscoveryBadgePublisherRules()
    {
        _mocker.Use(Options.Create(new ContentOptions
        {
            BucketName = _fixture.Create<string>(), HomepageKey = "h", PreProcessedHomepageKey = "p",
            SubjectsKey = "s", PeopleKey = "pe", FlairsKey = "f", LanguagesKey = "l", DiscoveryInfoKey = "d",
            SearchSuggestionsKey = "ss"
        }));
        _mocker.GetMock<TimeProvider>().Setup(x => x.GetUtcNow()).Returns(_now);
        _mocker.GetMock<IAmazonS3>()
            .Setup(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()))
            .Callback((PutObjectRequest r, CancellationToken _) => _puts.Add(r))
            .ReturnsAsync(new PutObjectResponse());
        _mocker.GetMock<IDiscoverySubmissionsRepository>()
            .Setup(x => x.GetByStatus(It.IsAny<DiscoverySubmissionStatus>(), It.IsAny<CancellationToken>()))
            .Returns((DiscoverySubmissionStatus status, CancellationToken _) =>
                _queue.GetValueOrDefault(status, []).ToAsyncEnumerable());
        _mocker.GetMock<IDiscoveryIdentityHoldStore>()
            .Setup(x => x.ListOpen(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _holds.ToArray());
    }

    private DiscoveryBadgePublisher Sut() => _mocker.CreateInstance<DiscoveryBadgePublisher>();
    private IDiscoverySubmissionsRepository Submissions => _mocker.Get<IDiscoverySubmissionsRepository>();
    private IDiscoveryIdentityHoldStore Holds => _mocker.Get<IDiscoveryIdentityHoldStore>();

    private void Queue(DiscoverySubmissionStatus status, string submitter, params string[] supervisors)
    {
        if (!_queue.TryGetValue(status, out var list))
        {
            _queue[status] = list = [];
        }

        list.Add(new DiscoverySubmission
        {
            Id = _fixture.Create<Guid>(),
            Status = status,
            SubmitterSubject = submitter,
            SupervisorSubjects = supervisors.Length > 0 ? supervisors : null,
            ReportComment = _fixture.Create<string>()
        });
    }

    private JsonElement Published() => JsonDocument.Parse(_puts.Single().ContentBody).RootElement;

    [Fact(DisplayName =
        "The pending badge data holds only the expiry of each Staged and AwaitingSupervisorReview item, in UTC order, with no submitter or link (#2331).")]
    public async Task PendingDataHoldsExpiriesOnly()
    {
        // Arrange
        var soon = _now.UtcDateTime.AddDays(1);
        var later = _now.UtcDateTime.AddDays(2);
        var source = _mocker.GetMock<IStagedSubmissionRepository>();
        source.Setup(x => x.GetByState(StagedSubmissionState.Staged, It.IsAny<CancellationToken>()))
            .Returns(new[] { Waiting(later), Waiting(soon) }.ToAsyncEnumerable());
        source.Setup(x => x.GetByState(StagedSubmissionState.AwaitingSupervisorReview, It.IsAny<CancellationToken>()))
            .Returns(new[] { Waiting(later) }.ToAsyncEnumerable());

        // Act
        await Sut().PublishPendingSubmissions(source.Object);

        // Assert
        _puts.Single().Key.Should().Be("pending-submission-badges");
        var published = Published();
        published.EnumerateObject().Select(x => x.Name).Should()
            .BeEquivalentTo("version", "publishedAt", "staged", "awaitingSupervisorReview");
        published.GetProperty("staged").EnumerateArray().Select(x => x.GetDateTime()).Should().Equal(soon, later);
        published.GetProperty("awaitingSupervisorReview").EnumerateArray().Select(x => x.GetDateTime())
            .Should().Equal(later);
    }

    private StagedSubmission Waiting(DateTime expiresAt) => new()
    {
        Id = _fixture.Create<Guid>(),
        ExpiresAt = expiresAt,
        SubmittedUrl = new Uri($"https://{_fixture.Create<Guid>():N}.example/episode"),
        NormalisedUrls = [],
        Submitter = new StagedSubmissionSubmitter { Subject = _fixture.Create<string>(), Permission = "submit" }
    };

    [Fact(DisplayName =
        "The submission badge data counts the queue statuses Pending, ApplyFailed, PartiallyApplied and Applying, and no finished status.")]
    public async Task CountsQueueStatusesOnly()
    {
        // Arrange
        var submitter = _fixture.Create<string>();
        foreach (var status in Enum.GetValues<DiscoverySubmissionStatus>())
        {
            Queue(status, submitter);
        }

        // Act
        await Sut().PublishSubmissions(Submissions);

        // Assert
        var entry = Published().GetProperty("entries").EnumerateArray().Single();
        entry.GetProperty("count").GetInt32().Should().Be(4);
        entry.TryGetProperty("supervisors", out _).Should().BeFalse();
        _puts.Single().Key.Should().Be("discovery-submission-badges");
    }

    [Fact(DisplayName =
        "The submission badge data is grouped by submitter and supervisor list (in any order) and holds hashed subjects only: no ids, comments or raw subjects.")]
    public async Task PublishesHashedSubjectsAndCountsOnly()
    {
        // Arrange
        var submitter = _fixture.Create<string>();
        var first = _fixture.Create<string>();
        var second = _fixture.Create<string>();
        Queue(DiscoverySubmissionStatus.Pending, submitter, first, second);
        Queue(DiscoverySubmissionStatus.Applying, submitter, second, first);
        Queue(DiscoverySubmissionStatus.Pending, submitter, first);

        // Act
        await Sut().PublishSubmissions(Submissions);

        // Assert
        var root = Published();
        root.GetProperty("version").GetInt32().Should().Be(1);
        root.GetProperty("publishedAt").GetDateTime().Should().Be(_now.UtcDateTime);
        var entries = root.GetProperty("entries").EnumerateArray().ToArray();
        entries.Select(x => x.GetProperty("count").GetInt32()).Should().BeEquivalentTo([2, 1]);
        entries.Should().OnlyContain(x =>
            x.GetProperty("submitter").GetString() == DiscoveryBadgePublisher.HashSubject(submitter));
        entries.SelectMany(x => x.EnumerateObject().Select(p => p.Name)).Distinct()
            .Should().BeEquivalentTo("submitter", "supervisors", "count");
        _puts.Single().ContentBody.Should().NotContain(submitter).And.NotContain(first);
    }

    [Fact(DisplayName = "A subject is published as the lower-case hex SHA-256 of its UTF-8 bytes.")]
    public void HashIsSha256Hex()
    {
        // Arrange
        const string subject = "abc";

        // Act
        var hash = DiscoveryBadgePublisher.HashSubject(subject);

        // Assert
        hash.Should().Be("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    }

    [Fact(DisplayName =
        "Each open identity hold is published as its UTC expiry (last write plus ttl), so the reader can drop it when Cosmos expires it with no write.")]
    public async Task PublishesHoldExpiries()
    {
        // Arrange
        var written = _now.ToUnixTimeSeconds();
        var ttl = _fixture.Create<int>();
        _holds.Add(new DiscoveryIdentityHold { Id = _fixture.Create<Guid>(), Timestamp = written, TimeToLiveSeconds = ttl });
        _holds.Add(new DiscoveryIdentityHold { Id = _fixture.Create<Guid>(), Timestamp = written, TimeToLiveSeconds = null });

        // Act
        await Sut().PublishIdentityHolds(Holds);

        // Assert
        var expiries = Published().GetProperty("expiresAt").EnumerateArray().Select(x => x.GetString()).ToArray();
        expiries.Should().OnlyContain(x => x!.EndsWith('Z'));
        expiries.Select(x => DateTimeOffset.Parse(x!).ToUnixTimeSeconds()).Should().BeEquivalentTo(
            [written + ttl, written + DiscoveryIdentityHold.OpenTimeToLiveSeconds]);
        _puts.Single().Key.Should().Be("discovery-hold-badges");
    }

    [Fact(DisplayName = "With nothing waiting, both objects are still published (empty), so published zero differs from not yet published.")]
    public async Task PublishesEmptyState()
    {
        // Arrange
        var sut = Sut();

        // Act
        await sut.PublishSubmissions(Submissions);
        await sut.PublishIdentityHolds(Holds);

        // Assert
        _puts.Select(x => x.Key).Should().Equal("discovery-submission-badges", "discovery-hold-badges");
    }

    [Fact(DisplayName = "Publishing is best effort: an R2 or Cosmos failure is swallowed.")]
    public async Task NeverThrows()
    {
        // Arrange
        _mocker.GetMock<IAmazonS3>()
            .Setup(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AmazonS3Exception(_fixture.Create<string>()));
        _mocker.GetMock<IDiscoveryIdentityHoldStore>()
            .Setup(x => x.ListOpen(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException());
        var sut = Sut();

        // Act
        var act = async () =>
        {
            await sut.PublishSubmissions(Submissions);
            await sut.PublishIdentityHolds(Holds);
        };

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact(DisplayName =
        "Every submission write that takes effect (added, state changed, discarded) republishes; a lost ETag race does not.")]
    public async Task SubmissionWritesRepublish()
    {
        // Arrange
        var publisher = _mocker.GetMock<IDiscoveryBadgePublisher>();
        var sut = _mocker.CreateInstance<BadgePublishingDiscoverySubmissionsRepository>();
        var submission = new DiscoverySubmission { Id = _fixture.Create<Guid>(), SubmitterSubject = _fixture.Create<string>() };
        var current = _fixture.Create<string>();
        _mocker.GetMock<IDiscoverySubmissionsRepository>()
            .Setup(x => x.TryReplace(submission, current, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_fixture.Create<string>());

        // Act
        await sut.Save(submission);
        await sut.TryReplace(submission, current);
        await sut.TryReplace(submission, _fixture.Create<string>());
        await sut.Delete(submission.Id);

        // Assert
        publisher.Verify(x => x.PublishSubmissions(Submissions), Times.Exactly(3));
    }

    [Fact(DisplayName = "Every identity hold write (added, resolved, dismissed) republishes; reads do not.")]
    public async Task HoldWritesRepublish()
    {
        // Arrange
        var publisher = _mocker.GetMock<IDiscoveryBadgePublisher>();
        var sut = _mocker.CreateInstance<BadgePublishingDiscoveryIdentityHoldStore>();
        var hold = new DiscoveryIdentityHold { Id = _fixture.Create<Guid>() };

        // Act
        await sut.Get(hold.Id);
        await sut.ListOpen();
        await sut.Save(hold);

        // Assert
        publisher.Verify(x => x.PublishIdentityHolds(Holds), Times.Once);
    }

    [Fact(DisplayName = "The refresh republishes both objects from the store: the first publication and the repair of a missed one.")]
    public async Task RefreshRepublishesBoth()
    {
        // Arrange
        var publisher = _mocker.GetMock<IDiscoveryBadgePublisher>();
        var sut = _mocker.CreateInstance<DiscoveryBadgeRefresher>();

        // Act
        await sut.Refresh();

        // Assert
        publisher.Verify(x => x.PublishSubmissions(Submissions), Times.Once);
        publisher.Verify(x => x.PublishIdentityHolds(Holds), Times.Once);
    }

    [Fact(DisplayName = "Publish-on-write wraps the registered stores, so every consumer in the writing host publishes.")]
    public void DecoratesRegisteredStores()
    {
        // Arrange
        var services = new ServiceCollection()
            .AddSingleton<IDiscoverySubmissionsRepository>(_ => Submissions)
            .AddSingleton<IDiscoveryIdentityHoldStore>(_ => Holds)
            .AddScoped<IDiscoveryBadgePublisher>(_ => _mocker.Get<IDiscoveryBadgePublisher>());

        // Act
        services.AddDiscoveryBadgePublishingOnWrite();

        // Assert
        using var scope = services.BuildServiceProvider(validateScopes: true).CreateScope();
        scope.ServiceProvider.GetRequiredService<IDiscoverySubmissionsRepository>()
            .Should().BeOfType<BadgePublishingDiscoverySubmissionsRepository>();
        scope.ServiceProvider.GetRequiredService<IDiscoveryIdentityHoldStore>()
            .Should().BeOfType<BadgePublishingDiscoveryIdentityHoldStore>();
    }
}
