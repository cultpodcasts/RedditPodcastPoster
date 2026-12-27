using Azure.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Telemetry;

public class MemoryProbePeakRules
{
    [Fact(DisplayName =
        "Both memory probe lines carry the process's peak working set, because a spike released before the request " +
        "ends does not show in the samples (#1949).")]
    public void both_lines_carry_the_peak()
    {
        // Arrange
        var lines = new List<string>();
        var logger = new AutoMocker().GetMock<ILogger>();
        logger.Setup(x => x.Log(
                It.IsAny<LogLevel>(), It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
            .Callback((IInvocation call) => lines.Add(Convert.ToString(call.Arguments[2])!));

        // Act
        new MemoryProbeSession(logger.Object, "probe", Guid.NewGuid().ToString("N")).End();

        // Assert
        lines.Should().HaveCount(2).And.OnlyContain(x => x.Contains("peak-working-set-bytes='"));
    }
}
