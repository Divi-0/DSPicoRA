using DSPicoRA.Companion.Features.Connection;

namespace DSPicoRA.Companion.Tests.Features.Connection;

/// <summary>On Linux the DSpico's port is found by the PRODUCT line of its USB interface's uevent in sysfs.</summary>
public class DsPortsTests
{
    [Theory]
    [InlineData("PRODUCT=1209/1/100", true)]
    [InlineData("PRODUCT=1209/0001/0100", true)]
    [InlineData("PRODUCT=1209/2/100", false)]
    [InlineData("PRODUCT=2e8a/1/100", false)]
    [InlineData("PRODUCT=1209", false)]
    [InlineData("PRODUCT=", false)]
    public void GivenAUsbInterfaceUevent_WhenItIsChecked_ThenOnlyTheDsPicosIdsMatch(string productLine, bool isDsPico)
    {
        // Arrange
        string[] uevent = ["DEVTYPE=usb_interface", "DRIVER=cdc_acm", productLine, "TYPE=239/2/1", "INTERFACE=2/2/1"];

        // Act
        bool result = DsPorts.IsDsPicoInterface(uevent);

        // Assert
        result.ShouldBe(isDsPico);
    }

    [Fact]
    public void GivenAUeventWithoutAProductLine_WhenItIsChecked_ThenItIsNotTheDsPico()
    {
        // Arrange
        string[] uevent = ["DEVTYPE=usb_interface", "DRIVER=cdc_acm"];

        // Act
        bool result = DsPorts.IsDsPicoInterface(uevent);

        // Assert
        result.ShouldBeFalse();
    }
}
