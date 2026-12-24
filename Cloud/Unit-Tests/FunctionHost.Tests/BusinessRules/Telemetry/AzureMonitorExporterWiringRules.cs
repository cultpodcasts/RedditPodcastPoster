using Azure;
using Azure.Monitor.OpenTelemetry.Exporter;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Telemetry;

public class AzureMonitorExporterWiringRules
{
    [Fact(DisplayName =
        "The host's exporter takes the configured sampling ratio, with no traces-per-second limit and with logs not " +
        "sampled by trace, over the library's own defaults (#2060).")]
    public void exporter_takes_the_host_settings()
    {
        // Arrange
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["APPLICATIONINSIGHTS_SAMPLING_PERCENTAGE"] = "40"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddHostAzureMonitorTelemetry(configuration);

        // Act
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<AzureMonitorExporterOptions>>().Value;

        // Assert
        options.SamplingRatio.Should().Be(0.4f);
        options.TracesPerSecond.Should().BeNull();
        options.EnableTraceBasedLogsSampler.Should().BeFalse();
    }
}
