using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Azure.Functions.Worker.OpenTelemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Azure.Monitor.OpenTelemetry.Exporter;

namespace Azure;

public static class HostFactory
{
    public static IHost Create(
        string[] args,
        Action<IServiceCollection> configureServices,
        Action<IFunctionsWorkerApplicationBuilder>? configureWorker = null)
    {
        var builder = FunctionsApplication.CreateBuilder(args);
        var settings = HostStartupSettings.From(builder.Configuration);

        builder.Services.AddLogging();
        builder.Logging.AddConfiguration(builder.Configuration.GetSection("Logging"));
        ApplicationLogLevels.Configure(builder.Logging);

        builder.Logging.ConsoleWriteConfig();

        if (settings.EnableAzureMonitorExporter)
        {
            builder.Services.Configure<HostStartupSettings>(builder.Configuration);
            builder.Services
                .AddReducedAzureMonitorTelemetry()
                .AddOpenTelemetry()
                .UseFunctionsWorkerDefaults()
                .UseAzureMonitorExporter();
            builder.Services.AddOptions<AzureMonitorExporterOptions>()
                .Configure<IOptions<HostStartupSettings>>(ConfigureAzureMonitorExporter);
        }
        else
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole();
        }

        configureServices(builder.Services);
        configureWorker?.Invoke(builder);
        return builder.Build();
    }

    private static void ConfigureAzureMonitorExporter(
        AzureMonitorExporterOptions options,
        IOptions<HostStartupSettings> settings)
    {
        options.TracesPerSecond = null;
        options.SamplingRatio = settings.Value.TraceSamplingRatio;
        AzureMonitorExporterPolicy.Apply(options);
    }
}
