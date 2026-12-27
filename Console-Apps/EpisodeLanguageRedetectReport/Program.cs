using System.Reflection;
using CommandLine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Configuration;
using RedditPodcastPoster.Configuration.Extensions;
using EpisodeLanguageRedetectReport;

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

// Logs go to stderr so that stdout carries only the report.
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services.AddEpisodeLanguageRedetectReportConsoleServices();

using var host = builder.Build();

return await Parser.Default.ParseArguments<LanguageRedetectRequest>(args)
    .MapResult(async request =>
        {
            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };
            using var scope = host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<LanguageRedetectReportProcessor>()
                .Run(request, Console.Out, cts.Token);
        },
        _ => Task.FromResult(1));
