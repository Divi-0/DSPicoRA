using System.IO.Abstractions.TestingHelpers;
using DSPicoRA.Companion.Shared.Logging;

namespace DSPicoRA.Companion.Tests.Shared.Logging;

/// <summary>One log file per run, named after its start time.</summary>
public class SessionLogFileTests
{
    private static readonly string LogDir = MockUnixSupport.Path(@"C:\Users\tester\AppData\Local\DSPicoRA\logs");

    [Fact]
    public void GivenAStartTime_WhenNamingTheSessionLog_ThenTheFileIsNamedAfterThatTime()
    {
        // Arrange
        var start = new DateTime(2026, 12, 7, 14, 3, 22);

        // Act
        var file = new SessionLogFile(LogDir, start);

        // Assert
        file.Path.ShouldBe(Path.Combine(LogDir, "2026-12-07_14-03-22.log"));
    }
}
