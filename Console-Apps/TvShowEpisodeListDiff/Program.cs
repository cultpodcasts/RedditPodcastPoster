using System.Reflection;
using CommandLine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RedditPodcastPoster.Catalogue.Extensions;
using RedditPodcastPoster.Configuration;
using RedditPodcastPoster.Configuration.Extensions;
using RedditPodcastPoster.Persistence.Extensions;
using RedditPodcastPoster.TheTvdb.Extensions;
using TvShowEpisodeListDiff;

if (VersionInfo.TryHandleVersionRequest(args))
{
    return 0;
}

var builder = Host.CreateApplicationBuilder(args);

builder.Environment.ContentRootPath = Directory.GetCurrentDirectory();

builder.Configuration
    .AddJsonFile("appsettings.json", true)
    .AddEnvironmentVariables("RedditPodcastPoster_")
    .AddCommandLine(args)
    .AddSecrets(Assembly.GetExecutingAssembly());

builder.Services
    .AddLogging()
    .AddRepositories()
    .AddTheTvdbClient()
    .AddTvShowEpisodeListDiff()
    .AddScoped<Processor>()
    .AddHttpClient();

using var host = builder.Build();

return await Parser.Default.ParseArguments<TvShowEpisodeListDiffRequest>(args)
    .MapResult(async request =>
    {
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<Processor>().Process(request, cts.Token);
    },
    _ => Task.FromResult(-1));
