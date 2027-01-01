using System.Net;
using System.Text.Json;
using Microsoft.Azure.Cosmos;
using AutoFixture;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Providers;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace CosmosDbDownloader.Tests.BusinessRules;

/// <summary>
/// #1765: the downloader writes one JSON file per row for each durable container added to the backup. The downloader
/// writes relative to the current directory, so these tests run one at a time in a temporary directory.
/// </summary>
[Collection(nameof(CurrentDirectoryCollection))]
public sealed class DurableContainerDownloadRules : IDisposable
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly string _previousDirectory = Directory.GetCurrentDirectory();
    private readonly string _workDirectory;

    public DurableContainerDownloadRules()
    {
        _workDirectory = Path.Combine(Path.GetTempPath(), "cosmos-downloader-" + _fixture.Create<Guid>().ToString("N"));
        Directory.CreateDirectory(_workDirectory);
        Directory.SetCurrentDirectory(_workDirectory);
        _mocker.GetMock<IJsonSerializerOptionsProvider>()
            .Setup(x => x.GetJsonSerializerOptions())
            .Returns(new JsonSerializerOptions());
    }

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_previousDirectory);
        Directory.Delete(_workDirectory, true);
    }

    private static async IAsyncEnumerable<T> AsAsync<T>(IEnumerable<T> items)
    {
        foreach (var item in items)
        {
            await Task.Yield();
            yield return item;
        }
    }

    private Task Run(params string[] only) =>
        _mocker.CreateInstance<CosmosDbDownloader>().Run(new CosmosDbDownloaderRequest { Only = only });

    [Fact(DisplayName =
        "Cosmos dump: when newsshows is downloaded, then one file per news show is written under newsshow/ named by " +
        "its file key, because news shows are durable catalogue parents like news organisations.")]
    public async Task news_shows_are_written_named_by_file_key()
    {
        // Arrange
        var shows = _fixture.CreateMany<string>(2)
            .Select(name => new NewsShow(name.Replace('-', 'x')))
            .ToList();
        var repository = _mocker.GetMock<INewsShowRepository>();
        repository.Setup(x => x.Count()).ReturnsAsync(shows.Count);
        repository.Setup(x => x.GetAll()).Returns(() => AsAsync(shows));

        // Act
        await Run(DownloadContainerSelection.NewsShowsName);

        // Assert
        Directory.GetFiles("newsshow").Select(Path.GetFileNameWithoutExtension)
            .Should().BeEquivalentTo(shows.Select(s => s.FileKey));
    }

    [Fact(DisplayName =
        "Cosmos dump: when newspodcasts is downloaded, then one file per news podcast is written under newspodcast/ named " +
        "by its file key, because news podcasts are durable catalogue parents like podcasts.")]
    public async Task news_podcasts_are_written_named_by_file_key()
    {
        // Arrange
        var podcasts = _fixture.CreateMany<Guid>(2)
            .Select(id => new NewsPodcast { Id = id, FileKey = id.ToString("N") })
            .ToList();
        var repository = _mocker.GetMock<INewsPodcastRepository>();
        repository.Setup(x => x.Count()).ReturnsAsync(podcasts.Count);
        repository.Setup(x => x.GetAll()).Returns(() => AsAsync(podcasts));

        // Act
        await Run(DownloadContainerSelection.NewsPodcastsName);

        // Assert
        Directory.GetFiles("newspodcast").Select(Path.GetFileNameWithoutExtension)
            .Should().BeEquivalentTo(podcasts.Select(s => s.FileKey));
    }

    [Fact(DisplayName =
        "Cosmos dump: when the NewsPodcasts container is not provisioned yet, then it is skipped and the run succeeds, " +
        "because the code can ship before the infrastructure deploy creates it.")]
    public async Task missing_news_podcasts_container_is_skipped()
    {
        // Arrange
        _mocker.GetMock<INewsPodcastRepository>()
            .Setup(x => x.Count())
            .ThrowsAsync(new CosmosException("synthetic", HttpStatusCode.NotFound, 0, string.Empty, 0));

        // Act
        await Run(DownloadContainerSelection.NewsPodcastsName);

        // Assert
        Directory.Exists("newspodcast").Should().BeFalse();
    }

    [Fact(DisplayName =
        "Cosmos dump: when filekeyclaims is downloaded, then every claim row is written under filekeyclaim/ with the " +
        "colon of its id replaced, because committed and uncommitted claims are all backed up and ':' is not a valid " +
        "Windows file-name character.")]
    public async Task file_key_claims_all_rows_are_written_with_sanitised_names()
    {
        // Arrange
        var committed = new FileKeyClaim
        {
            Id = FileKeyClaim.DocumentIdFor(_fixture.Create<Guid>().ToString("N")),
            OwnerId = _fixture.Create<Guid>(),
            Committed = true,
            TimeToLiveSeconds = -1
        };
        var lease = new FileKeyClaim
        {
            Id = FileKeyClaim.DocumentIdFor(_fixture.Create<Guid>().ToString("N")),
            OwnerId = _fixture.Create<Guid>(),
            Committed = false,
            TimeToLiveSeconds = FileKeyClaim.UncommittedLifetimeSeconds
        };
        var claims = new[] { committed, lease };
        var reader = _mocker.GetMock<IFileKeyClaimBackupReader>();
        reader.Setup(x => x.Count(It.IsAny<CancellationToken>())).ReturnsAsync(claims.Length);
        reader.Setup(x => x.GetAll(It.IsAny<CancellationToken>())).Returns(() => AsAsync(claims));

        // Act
        await Run(DownloadContainerSelection.FileKeyClaimsName);

        // Assert
        Directory.GetFiles("filekeyclaim").Select(Path.GetFileNameWithoutExtension)
            .Should().BeEquivalentTo(claims.Select(c => c.Id.Replace(':', '_')));
        File.ReadAllText(Path.Combine("filekeyclaim", committed.Id.Replace(':', '_') + ".json"))
            .Should().Contain(committed.Id);
    }

    [Fact(DisplayName =
        "Cosmos dump: when discoverysubmissions is downloaded, then one file per submission is written under " +
        "discoverysubmission/ named by id, because submissions are durable audit records with no ttl.")]
    public async Task discovery_submissions_are_written_named_by_id()
    {
        // Arrange
        var submissions = _fixture.Build<DiscoverySubmission>().CreateMany(2).ToList();
        var repository = _mocker.GetMock<IDiscoverySubmissionsRepository>();
        repository.Setup(x => x.Count(It.IsAny<CancellationToken>())).ReturnsAsync(submissions.Count);
        repository.Setup(x => x.GetAll(It.IsAny<CancellationToken>())).Returns(() => AsAsync(submissions));

        // Act
        await Run(DownloadContainerSelection.DiscoverySubmissionsName);

        // Assert
        Directory.GetFiles("discoverysubmission").Select(Path.GetFileNameWithoutExtension)
            .Should().BeEquivalentTo(submissions.Select(s => s.Id.ToString()));
    }

    [Fact(DisplayName =
        "Cosmos dump: when a new durable container is empty, then the run succeeds and writes no files, " +
        "because an empty container is a valid backup.")]
    public async Task empty_new_containers_write_no_files()
    {
        // Arrange
        _mocker.GetMock<IFileKeyClaimBackupReader>()
            .Setup(x => x.Count(It.IsAny<CancellationToken>())).ReturnsAsync(0);
        _mocker.GetMock<IDiscoverySubmissionsRepository>()
            .Setup(x => x.Count(It.IsAny<CancellationToken>())).ReturnsAsync(0);

        // Act
        await Run(
            DownloadContainerSelection.FileKeyClaimsName,
            DownloadContainerSelection.DiscoverySubmissionsName);

        // Assert
        Directory.GetFiles("filekeyclaim").Should().BeEmpty();
        Directory.GetFiles("discoverysubmission").Should().BeEmpty();
    }
}

[CollectionDefinition(nameof(CurrentDirectoryCollection), DisableParallelization = true)]
public sealed class CurrentDirectoryCollection;
