using Api.Services.Discovery;
using Microsoft.Extensions.Options;
using Moq.AutoMock;
using RedditPodcastPoster.UrlSubmission.Staging;

namespace FunctionHost.Tests.Api.Services.Discovery;

/// <summary>Builds the discovery submit service with <c>submitStaging</c> set explicitly (off unless asked).</summary>
internal static class DiscoveryCurationSubmitServiceTestSupport
{
    public static DiscoveryCurationSubmitService CreateDiscoveryCurationSubmitService(
        this AutoMocker mocker, bool staging = false)
    {
        mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = staging }));
        return mocker.CreateInstance<DiscoveryCurationSubmitService>();
    }
}
