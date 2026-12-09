using Api;
using Api.Services.SubmitUrl;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;

namespace FunctionHost.Tests.Api;

public class StagedSubmissionPostCommitRegistrationTests
{
    [Fact(DisplayName =
        "Api IoC: with ValidateOnBuild on, the staged submission search uploader and post-commit step resolve, so a committed item's index and hero steps are wired at startup.")]
    public async Task staged_submission_post_commit_resolves_at_startup()
    {
        // Arrange
        var services = FunctionHostTestSupport.CreateServiceCollection(Ioc.ConfigureServices);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();

        // Act
        var uploader = scope.ServiceProvider.GetRequiredService<IStagedSubmissionSearchUploader>();
        var postCommit = scope.ServiceProvider.GetRequiredService<IStagedSubmissionPostCommit>();

        // Assert
        uploader.Should().BeOfType<StagedSubmissionSearchUploader>();
        postCommit.Should().BeOfType<StagedSubmissionPostCommit>();
    }
}
