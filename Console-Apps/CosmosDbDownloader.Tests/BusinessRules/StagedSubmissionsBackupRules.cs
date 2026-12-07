using System.Net;
using AutoFixture;
using FluentAssertions;
using Microsoft.Azure.Cosmos;

namespace CosmosDbDownloader.Tests.BusinessRules;

/// <summary>
/// #1678: Jon chose to include the StagedSubmissions container in Cosmos backups (#1211, Q8). The container is created
/// by a later infrastructure deploy, so until then the backup skips it instead of failing.
/// </summary>
public class StagedSubmissionsBackupRules
{
    private readonly Fixture _fixture = new();

    [Fact(DisplayName =
        "Cosmos dump: when no --only or --skip is set, then stagedsubmissions is selected with every other container, " +
        "because Jon chose to include staged submits in backups.")]
    public void default_selection_includes_staged_submissions()
    {
        // Arrange
        var request = new CosmosDbDownloaderRequest();

        // Act
        var selection = DownloadContainerSelection.FromRequest(request);

        // Assert
        selection.StagedSubmissions.Should().BeTrue();
        DownloadContainerSelection.AllNames.Should().Contain(DownloadContainerSelection.StagedSubmissionsName);
    }

    [Theory(DisplayName =
        "Cosmos dump: when --only names stagedsubmissions or one of its aliases, then only that container is " +
        "selected, because it is a single container with no family.")]
    [InlineData("stagedsubmissions")]
    [InlineData("staged")]
    [InlineData("staged-submissions")]
    public void only_staged_submissions_selects_it_alone(string name)
    {
        // Arrange
        var request = new CosmosDbDownloaderRequest { Only = [name] };

        // Act
        var selection = DownloadContainerSelection.FromRequest(request);

        // Assert
        selection.EnabledNames.Should().Equal(DownloadContainerSelection.StagedSubmissionsName);
    }

    [Fact(DisplayName =
        "Cosmos dump: when --skip names stagedsubmissions, then every other container is still selected, " +
        "because an operator can leave out the staging container.")]
    public void skip_staged_submissions_keeps_the_rest()
    {
        // Arrange
        var request = new CosmosDbDownloaderRequest { Skip = ["stagedsubmissions"] };

        // Act
        var selection = DownloadContainerSelection.FromRequest(request);

        // Assert
        selection.StagedSubmissions.Should().BeFalse();
        selection.Podcasts.Should().BeTrue();
        selection.EnabledNames.Should().HaveCount(DownloadContainerSelection.AllNames.Count - 1);
    }

    [Fact(DisplayName =
        "When Cosmos reports the optional container as not found, then the count is null so the backup skips it, " +
        "because the StagedSubmissions container may not be created yet.")]
    public async Task missing_container_count_is_null()
    {
        // Arrange
        Task<int> Count() => throw new CosmosException("synthetic", HttpStatusCode.NotFound, 0, string.Empty, 0);

        // Act
        var result = await OptionalContainer.CountOrNullWhenMissing(Count);

        // Assert
        result.Should().BeNull();
    }

    [Fact(DisplayName =
        "When the optional container exists, then its count is returned, because an existing container is backed up " +
        "like any other.")]
    public async Task existing_container_count_is_returned()
    {
        // Arrange
        var expected = _fixture.Create<int>();

        // Act
        var result = await OptionalContainer.CountOrNullWhenMissing(() => Task.FromResult(expected));

        // Assert
        result.Should().Be(expected);
    }

    [Fact(DisplayName =
        "When counting the optional container fails for another reason, then the failure surfaces, because only a " +
        "missing container may be skipped and an outage must not produce a silently incomplete backup.")]
    public async Task other_failures_surface()
    {
        // Arrange
        Task<int> Count() =>
            throw new CosmosException("synthetic", HttpStatusCode.ServiceUnavailable, 0, string.Empty, 0);

        // Act
        var act = () => OptionalContainer.CountOrNullWhenMissing(Count);

        // Assert
        await act.Should().ThrowAsync<CosmosException>();
    }
}
