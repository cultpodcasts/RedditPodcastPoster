using FluentAssertions;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Infrastructure;

public class AppInsightsDailyCapRules
{
    [Fact(DisplayName =
        "The Log Analytics daily cap is 0.5 GB for two weeks from deployment, so hours of logs are not lost while " +
        "the source of the volume is measured (#2027).")]
    public void daily_cap_is_half_a_gigabyte()
    {
        // Arrange
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(directory!.FullName, "Infrastructure")))
        {
            directory = directory.Parent;
        }

        // Act
        var bicep = File.ReadAllText(
            Path.Combine(directory.FullName, "Infrastructure", "function-application-insights.bicep"));

        // Assert
        bicep.Should().Contain("dailyQuotaGb: json('0.5')");
    }
}
