using Api.Services.Discovery;
using Microsoft.Extensions.Options;
using Moq.AutoMock;
using RedditPodcastPoster.UrlSubmission.Adaptors;
using RedditPodcastPoster.UrlSubmission.Staging;

namespace FunctionHost.Tests.Api.Services.Discovery;

/// <summary>Builds the discovery submit service with <c>submitStaging</c> set explicitly (off unless asked).</summary>
internal static class DiscoveryCurationSubmitServiceTestSupport
{
    public static DiscoveryCurationSubmitService CreateDiscoveryCurationSubmitService(
        this AutoMocker mocker, bool staging = false)
    {
        // The pure state mapping, real: the staging Immediate branch names outcomes as the flag-off ingest does (#1821).
        mocker.Use<ISubmitResultAdaptor>(new SubmitResultAdaptor());
        mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = staging }));
        return mocker.CreateInstance<DiscoveryCurationSubmitService>();
    }
}
