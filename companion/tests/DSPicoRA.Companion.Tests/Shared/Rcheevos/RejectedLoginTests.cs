using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Tests.Shared.Rcheevos;

/// <summary>Which failed logins mean the server refused the saved login (it is removed) and which may work on a retry
/// (it is kept). The codes are rcheevos' RC_* results.</summary>
public class RejectedLoginTests
{
    [Theory]
    [InlineData(-33)] // RC_ACCESS_DENIED
    [InlineData(-34)] // RC_INVALID_CREDENTIALS
    [InlineData(-35)] // RC_EXPIRED_TOKEN
    [InlineData(-39)] // RC_NOT_FOUND: server code "not_found", the account is gone or renamed
    [InlineData(-25)] // RC_INVALID_STATE: server code "invalid_parameter" or "missing_parameter"
    public void GivenTheServerRefusedTheLogin_WhenCheckingTheCode_ThenItIsARefusal(int code)
    {
        // Arrange: the code rcheevos gave the login (InlineData)

        // Act
        bool rejected = RcClient.IsRejectedLogin(code);

        // Assert
        rejected.ShouldBeTrue();
    }

    [Theory]
    [InlineData(-32)] // RC_NO_RESPONSE: offline
    [InlineData(-26)] // RC_INVALID_JSON: an error page instead of an answer
    [InlineData(-27)] // RC_API_FAILURE: an error without a code, as a server in trouble sends
    [InlineData(-31)] // RC_ABORTED
    public void GivenTheServerCouldNotAnswer_WhenCheckingTheCode_ThenItIsNoRefusal(int code)
    {
        // Arrange: the code rcheevos gave the login (InlineData)

        // Act
        bool rejected = RcClient.IsRejectedLogin(code);

        // Assert
        rejected.ShouldBeFalse();
    }
}
