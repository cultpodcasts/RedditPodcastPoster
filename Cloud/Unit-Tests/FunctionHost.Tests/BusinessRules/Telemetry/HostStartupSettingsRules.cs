using Azure;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Telemetry;

public class HostStartupSettingsRules
{
    private static HostStartupSettings Bind(params (string Key, string Value)[] settings) =>
        HostStartupSettings.From(new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => (string?)s.Value))
            .Build());

    [Theory(DisplayName =
        "The trace sampling ratio is the sampling percentage when it is valid, else the sampler argument, else 25%, " +
        "bound from the app settings the infrastructure writes.")]
    [InlineData("10", "0.5", 0.10f)]
    [InlineData("junk", "0.5", 0.5f)]
    [InlineData("0", "2", 0.25f)]
    [InlineData("", "", 0.25f)]
    public void sampling_ratio_comes_from_the_bound_settings(string percentage, string argument, float expected)
    {
        // Arrange
        var settings = Bind(("APPLICATIONINSIGHTS_SAMPLING_PERCENTAGE", percentage), ("OTEL_TRACES_SAMPLER_ARG", argument));

        // Act
        var ratio = settings.TraceSamplingRatio;

        // Assert
        ratio.Should().BeApproximately(expected, 0.0001f);
    }

    [Theory(DisplayName =
        "Azure Monitor export is on only outside development with a connection string.")]
    [InlineData("Production", "InstrumentationKey=x", true)]
    [InlineData("development", "InstrumentationKey=x", false)]
    [InlineData("Production", "", false)]
    public void export_needs_a_connection_string_outside_development(
        string environment, string connectionString, bool expected)
    {
        // Arrange
        var settings = Bind(("DOTNET_environment", environment),
            ("APPLICATIONINSIGHTS_CONNECTION_STRING", connectionString));

        // Act
        var enabled = settings.EnableAzureMonitorExporter;

        // Assert
        enabled.Should().Be(expected);
    }
}
