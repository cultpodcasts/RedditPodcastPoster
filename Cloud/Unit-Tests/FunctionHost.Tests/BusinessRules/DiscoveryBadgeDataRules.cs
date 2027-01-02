using Amazon.S3;
using Amazon.S3.Model;
using Api;
using Api.Models;
using Api.Services.Discovery;
using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.ContentPublisher.Configuration;
using RedditPodcastPoster.ContentPublisher.Models;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using System.Text.Json;
using Xunit;

namespace FunctionHost.Tests.BusinessRules;

public class DiscoveryBadgeDataRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "A reader applying the published submission badge data counts exactly what the Azure supervisor queue counts for the same caller.")]
    public async Task PublishedDataGivesTheSameCountPerCaller()
    {
        // Arrange
        var subjects = _fixture.CreateMany<string>(3).ToArray();
        string[][] supervisorLists = [[], [subjects[0]], [subjects[1], subjects[2]]];
        var queue = subjects
            .SelectMany(submitter => supervisorLists.Select(supervisors => new DiscoverySubmission
            {
                Id = _fixture.Create<Guid>(),
                Status = DiscoverySubmissionStatus.Pending,
                SubmitterSubject = submitter,
                SupervisorSubjects = supervisors.Length > 0 ? supervisors : null
            }))
            .ToArray();
        _mocker.GetMock<IDiscoverySubmissionsRepository>()
            .Setup(x => x.GetByStatus(It.IsAny<DiscoverySubmissionStatus>(), It.IsAny<CancellationToken>()))
            .Returns((DiscoverySubmissionStatus status, CancellationToken _) =>
                queue.Where(x => x.Status == status).ToAsyncEnumerable());
        var body = string.Empty;
        _mocker.GetMock<IAmazonS3>()
            .Setup(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()))
            .Callback((PutObjectRequest r, CancellationToken _) => body = r.ContentBody)
            .ReturnsAsync(new PutObjectResponse());
        _mocker.Use(TimeProvider.System);
        _mocker.Use(Options.Create(new ContentOptions
        {
            BucketName = "content", HomepageKey = "h", PreProcessedHomepageKey = "p", SubjectsKey = "s",
            PeopleKey = "pe", FlairsKey = "f", LanguagesKey = "l", DiscoveryInfoKey = "d", SearchSuggestionsKey = "ss"
        }));
        SupervisionCaller[] callers =
        [
            .. subjects.Select(x => new SupervisionCaller(x, false, true)),
            new SupervisionCaller(_fixture.Create<string>(), false, true),
            new SupervisionCaller(subjects[0], true, false),
            new SupervisionCaller(subjects[1], false, false)
        ];

        // Act
        await _mocker.CreateInstance<DiscoveryBadgePublisher>()
            .PublishSubmissions(_mocker.Get<IDiscoverySubmissionsRepository>());

        // Assert
        var published = JsonSerializer.Deserialize<DiscoverySubmissionBadges>(body,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        foreach (var caller in callers)
        {
            var hash = DiscoveryBadgePublisher.HashSubject(caller.Subject);
            var read = published.Entries
                .Where(x => caller.IsAdmin || caller.IsSupervisor && x.Submitter != hash &&
                    (x.Supervisors == null || x.Supervisors.Contains(hash)))
                .Sum(x => x.Count);
            read.Should().Be(queue.Count(x => DiscoverySubmissionRules.CanReview(caller, x)));
        }
    }

    [Fact(DisplayName =
        "Api host: submissions, identity holds and staged submissions are written through the badge-publishing stores, so every change republishes.")]
    public async Task ApiHostWritesPublish()
    {
        // Arrange
        var services = FunctionHostTestSupport.CreateServiceCollection(Ioc.ConfigureServices);
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        // Act
        var submissions = scope.ServiceProvider.GetRequiredService<IDiscoverySubmissionsRepository>();
        var holds = scope.ServiceProvider.GetRequiredService<IDiscoveryIdentityHoldStore>();

        var staged = scope.ServiceProvider.GetRequiredService<IStagedSubmissionRepository>();

        // Assert
        staged.Should().BeOfType<BadgePublishingStagedSubmissionRepository>();
        submissions.Should().BeOfType<BadgePublishingDiscoverySubmissionsRepository>();
        holds.Should().BeOfType<BadgePublishingDiscoveryIdentityHoldStore>();
    }
}
