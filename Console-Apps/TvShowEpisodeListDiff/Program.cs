using System.Reflection;
using CommandLine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Configuration;
using RedditPodcastPoster.Configuration.Extensions;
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

// Logs go to stderr so that stdout carries only the report (--json is meant to be redirected).
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services.AddTvShowEpisodeListDiffConsoleServices();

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
