using DSPicoRA.Companion.Features.Connection;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Shared.Protocol;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Tests.Features.Connection;

/// <summary>The status pill names the state in a few words: the account step while logged out, the cause of an error.</summary>
public class ConnectionViewModelTests
{
    private static readonly RcUser User = new("tester", "tester", "", 0, 0);
    private static readonly InfoBlock Info = new(2, 0xF, "A8TP", "9aad4afbb09bc873ae819bb74f238986");

    [Theory]
    [InlineData(EngineState.WaitingForDs, "Waiting for the DS")]
    [InlineData(EngineState.ConnectAppRunning, "Connect App running, start a game")]
    public void GivenNoUserLoggedIn_WhenTheStatusArrives_ThenThePillAsksToLogIn(EngineState state, string message)
    {
        // Arrange
        var vm = new ConnectionViewModel();
        var status = Status(state, message, user: null);

        // Act
        vm.Apply(status, LinkDiagnosis.Of(status));

        // Assert
        vm.StateText.ShouldBe("Log in");
        vm.StateIsWarn.ShouldBeTrue();
    }

    [Theory]
    [InlineData("Can't open COM3: Could not find file 'COM3'.", false, "No port")]
    [InlineData("The port is open but no frame packets arrive. Start dspicora.nds on the DS, then the game.", false, "DS silent")]
    [InlineData("This loader has no info block.", false, "Update loader")]
    [InlineData("Loading the game failed: Could not reach retroachievements.org", true, "Set failed")]
    [InlineData("This achievement set needs 117 memory reads, but the DS can send only 63. Its achievements can't run on the DS yet.",
        true, "Set too big")]
    public void GivenAnError_WhenTheStatusArrives_ThenThePillNamesItsCause(string message, bool hashKnown, string pill)
    {
        // Arrange
        var vm = new ConnectionViewModel();
        var status = Status(EngineState.Error, message, User, hashKnown ? Info : null);

        // Act
        vm.Apply(status, LinkDiagnosis.Of(status));

        // Assert
        vm.StateText.ShouldBe(pill);
        vm.StateIsError.ShouldBeTrue();
    }

    [Fact]
    public void GivenARomWithoutASet_WhenTheStatusArrives_ThenThePillSaysSo()
    {
        // Arrange
        var vm = new ConnectionViewModel();
        var status = Status(EngineState.NoGame, "RetroAchievements doesn't know this ROM", User, Info);

        // Act
        vm.Apply(status, LinkDiagnosis.Of(status));

        // Assert
        vm.StateText.ShouldBe("No set for this ROM");
        vm.StateIsWarn.ShouldBeTrue();
    }

    private static EngineStatus Status(EngineState state, string message, RcUser? user, InfoBlock? info = null) =>
        new(state, message, "COM3", info, user, null, null, null, new LinkStats(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
}
