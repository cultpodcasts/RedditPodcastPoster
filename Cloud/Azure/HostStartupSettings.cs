using Microsoft.Extensions.Configuration;

namespace Azure;

/// <summary>
/// The settings <see cref="HostFactory"/> needs while it builds the host, before there is a service provider, bound in
/// one place from the app settings. Registered as options too, for the exporter's configuration.
/// </summary>
public class HostStartupSettings
{
    private const float DefaultTraceSamplingRatio = 0.25f;

    [ConfigurationKeyName("DOTNET_environment")]
    public string? Environment { get; set; }

    [ConfigurationKeyName("APPLICATIONINSIGHTS_CONNECTION_STRING")]
    public string? ApplicationInsightsConnectionString { get; set; }

    /// <summary>Text, so an unreadable value falls back instead of failing the host.</summary>
    [ConfigurationKeyName("APPLICATIONINSIGHTS_SAMPLING_PERCENTAGE")]
    public string? SamplingPercentage { get; set; }

    [ConfigurationKeyName("OTEL_TRACES_SAMPLER_ARG")]
    public string? TracesSamplerArgument { get; set; }

    public static HostStartupSettings From(IConfiguration configuration) =>
        configuration.Get<HostStartupSettings>() ?? new HostStartupSettings();

    public bool IsDevelopment => string.Equals(Environment, "development", StringComparison.OrdinalIgnoreCase);

    public bool EnableAzureMonitorExporter =>
        !IsDevelopment && !string.IsNullOrWhiteSpace(ApplicationInsightsConnectionString);

    public float TraceSamplingRatio
    {
        get
        {
            if (float.TryParse(SamplingPercentage, out var percentage) && percentage is > 0 and <= 100)
            {
                return percentage / 100f;
            }

            return float.TryParse(TracesSamplerArgument, out var ratio) && ratio is > 0 and <= 1
                ? ratio
                : DefaultTraceSamplingRatio;
        }
    }
}
