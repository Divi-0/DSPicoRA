using System.IO.Abstractions.TestingHelpers;
using DSPicoRA.Companion.Features.Settings;

namespace DSPicoRA.Companion.Tests.Features.Settings;

/// <summary>"Keep me logged in" in the settings file: the user's choice only, never the token.</summary>
public class KeepLoggedInSettingTests
{
    private static readonly string SettingsPath = MockUnixSupport.Path(@"C:\Users\tester\AppData\Roaming\DSPicoRA\settings.json");

    private readonly MockFileSystem _fileSystem;

    public KeepLoggedInSettingTests()
    {
        _fileSystem = new MockFileSystem();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GivenTheChoiceWasSaved_WhenLoadingTheSettings_ThenItIsBack(bool keepLoggedIn)
    {
        // Arrange
        var settings = CompanionSettings.Load(SettingsPath, _fileSystem);
        settings.Username = "tester";
        settings.KeepLoggedIn = keepLoggedIn;
        settings.Save();

        // Act
        var loaded = CompanionSettings.Load(SettingsPath, _fileSystem);

        // Assert
        loaded.KeepLoggedIn.ShouldBe(keepLoggedIn);
    }

    [Fact]
    public void GivenAnOlderSettingsFile_WhenLoadingIt_ThenKeepLoggedInIsOff()
    {
        // Arrange
        _fileSystem.AddFile(SettingsPath, new MockFileData("""{"Username":"tester","PlaySound":true}"""));

        // Act
        var settings = CompanionSettings.Load(SettingsPath, _fileSystem);

        // Assert
        settings.KeepLoggedIn.ShouldBeFalse();
    }

    [Fact]
    public void GivenKeepLoggedInIsOn_WhenSaving_ThenTheFileHasTheChoiceButNoToken()
    {
        // Arrange
        var settings = CompanionSettings.Load(SettingsPath, _fileSystem);
        settings.Username = "tester";
        settings.KeepLoggedIn = true;

        // Act
        settings.Save();

        // Assert
        string text = _fileSystem.File.ReadAllText(SettingsPath);
        text.ShouldContain("\"KeepLoggedIn\": true");
        text.ShouldNotContain("Token");
    }
}
