// Unit tests of the Connect App's USB device (dspicora-app dsusb.c), run against the simulated cart and PC.
#include <string.h>
#include "dsusb.h"
#include "ra_protocol.h"
#include "unit.h"
#include "simcart.h"
#include "simhost.h"

#define EP_OUT 0x02
#define EP_IN  0x82

static uint8_t sReceived[512];
static uint32_t sReceivedLength;
static int sReceiveCalls;
static int sHoldRx;
static int sSetupLogs;
static uint8_t sLastLoggedRequest;

static void pollFrame(void);
static void startUsb(void);
static void connectUsb(void);
static void recordReceive(const u8* data, u32 length);
static bool holdRx(void);
static void recordSetup(u8 bmRequestType, u8 bRequest, u16 wValue, u16 wIndex, u16 wLength);

// ============================================================================================ start and stop

TEST(GivenAFreshCart_WhenUsbStarts_ThenTheInitIsCountedAndTheInterruptStaysOff)
{
    // Arrange: a cart that has just powered up
    // Act
    bool started = dsusb_start();
    // Assert
    CHECK(started);
    CHECK(gDsUsb.started);
    CHECK_EQ(sim_count(0xE8, 0x01), 1);
    CHECK_EQ(sim_inits(), 1);
    CHECK_EQ(dsusb_initsUsed(), 1);
    CHECK(!gSim.irqEnabled);
}

TEST(GivenThreeInitsSincePowerUp_WhenUsbStarts_ThenItRefuses)
{
    // Arrange
    sim_setInits(3);
    // Act
    bool started = dsusb_start();
    // Assert
    CHECK(!started);
    CHECK(!gDsUsb.started);
    CHECK_EQ(sim_count(0xE8, 0x01), 0);
}

TEST(GivenTheInitRecordDoesntStick_WhenUsbStarts_ThenItRefuses)
{
    // Arrange
    gSim.readOnlyBuffer[RA_USB_INITS_EP] = 1;
    // Act
    bool started = dsusb_start();
    // Assert
    CHECK(!started);
    CHECK_EQ(sim_count(0xE8, 0x01), 0);
}

TEST(GivenUsbStartedAndStoppedThisBoot_WhenItStartsAgain_ThenItConnectsWithoutAnotherInit)
{
    // Arrange
    dsusb_start();
    dsusb_stop();
    // Act
    bool started = dsusb_start();
    // Assert
    CHECK(started);
    CHECK_EQ(sim_count(0xE8, 0x01), 1);
    CHECK_EQ(sim_count(0xE8, 0x04), 1);
    CHECK_EQ(sim_inits(), 1);
}

TEST(GivenUsbStarted_WhenItStops_ThenItDisconnectsWithoutDeinit)
{
    // Arrange
    dsusb_start();
    // Act
    dsusb_stop();
    // Assert: E8 0F would hang the firmware (the simulation fails the test on it)
    CHECK(!gDsUsb.started);
    CHECK(!gSim.connected);
    CHECK_EQ(sim_count(0xE8, 0x05), 1);
    CHECK_EQ(sim_count(0xE8, 0x0F), 0);
}

TEST(GivenUsbNotStarted_WhenItStops_ThenNoCardCommandIsSent)
{
    // Arrange: nothing started
    // Act
    dsusb_stop();
    // Assert
    CHECK_EQ(gSim.logCount, 0);
}

TEST(GivenUsbNotStarted_WhenPolled_ThenNoCardCommandIsSent)
{
    // Arrange: nothing started
    // Act
    u32 processed = dsusb_poll(24, 2);
    // Assert
    CHECK_EQ(processed, 0);
    CHECK_EQ(gSim.logCount, 0);
}

// ============================================================================================ enumeration

TEST(GivenUsbStarted_WhenThePcEnumeratesAndOpensThePort_ThenTheDeviceIsConfiguredWithDtr)
{
    // Arrange
    startUsb();
    // Act
    host_enumerate(pollFrame);
    host_openPort(pollFrame);
    // Assert
    CHECK(gDsUsb.configured);
    CHECK(gDsUsb.dtr);
    CHECK_EQ(gDsUsb.address, HOST_DEVICE_ADDRESS);
    CHECK(dsusb_ctrlIdle());
}

TEST(GivenUsbStarted_WhenThePcAsksForTheDeviceDescriptor_ThenItGetsTheDspicoraIdentity)
{
    // Arrange
    startUsb();
    uint8_t descriptor[64];
    // Act
    int length = host_controlIn(pollFrame, 0x80, 6, 0x0100, 0, 64, descriptor);
    // Assert
    CHECK_EQ(length, 18);
    CHECK_EQ(host_get16(descriptor + 8), RA_USB_VID);
    CHECK_EQ(host_get16(descriptor + 10), RA_USB_PID);
}

TEST(GivenUsbStarted_WhenThePcAsksForTheMicrosoftOsString_ThenTheDeviceStalls)
{
    // Arrange
    startUsb();
    uint8_t descriptor[18];
    // Act
    int length = host_controlIn(pollFrame, 0x80, 6, 0x03EE, 0, 18, descriptor);
    // Assert
    CHECK_EQ(length, -1);
    CHECK_EQ(gDsUsb.stalls, 1);
}

TEST(GivenUsbStarted_WhenThePcAsksForTheDeviceQualifier_ThenTheDeviceStalls)
{
    // Arrange
    startUsb();
    uint8_t descriptor[10];
    // Act
    int length = host_controlIn(pollFrame, 0x80, 6, 0x0600, 0, 10, descriptor);
    // Assert
    CHECK_EQ(length, -1);
}

TEST(GivenAConfiguredDevice_WhenThePcClearsTheOutEndpointsHalt_ThenTheFirmwareResetsItsToggle)
{
    // Arrange
    connectUsb();
    // Act
    int result = host_controlNoData(pollFrame, 0x02, 1, 0, EP_OUT);
    // Assert
    CHECK_EQ(result, 0);
    CHECK_EQ(gSim.clearStalls[EP_OUT], 1);
    CHECK_EQ(gDsUsb.clearHalts, 1);
}

TEST(GivenAConfiguredDevice_WhenThePcClearsADeviceFeature_ThenNoEndpointIsTouched)
{
    // Arrange
    connectUsb();
    // Act: CLEAR_FEATURE(DEVICE_REMOTE_WAKEUP)
    int result = host_controlNoData(pollFrame, 0x00, 1, 1, 0);
    // Assert
    CHECK_EQ(result, 0);
    CHECK_EQ(sim_count(0xE8, 0x0A), 0);
}

TEST(GivenASetupLogger_WhenThePcEnumerates_ThenEveryRequestButGetDescriptorIsLogged)
{
    // Arrange
    startUsb();
    dsusb_onSetupLog = recordSetup;
    // Act
    host_enumerate(pollFrame);
    // Assert: SET_ADDRESS, SET_CONFIGURATION, SET_LINE_CODING
    CHECK_EQ(sSetupLogs, 3);
    CHECK_EQ(sLastLoggedRequest, 0x20);
}

TEST(GivenAConfiguredDevice_WhenTheBusIsReset_ThenItIsUnconfiguredAtAddress0)
{
    // Arrange
    connectUsb();
    sim_busReset();
    // Act
    pollFrame();
    // Assert
    CHECK(!gDsUsb.configured);
    CHECK(!gDsUsb.dtr);
    CHECK_EQ(gDsUsb.address, 0);
    CHECK_EQ(gDsUsb.busResets, 1);
}

TEST(GivenUsbStarted_WhenTheBusIsSuspended_ThenTheDeviceSaysSo)
{
    // Arrange
    startUsb();
    sim_event(SIM_EVENT_SUSPEND);
    // Act
    pollFrame();
    // Assert
    CHECK(gDsUsb.suspended);
}

TEST(GivenASuspendedBus_WhenItResumes_ThenTheDeviceIsNoLongerSuspended)
{
    // Arrange
    startUsb();
    sim_event(SIM_EVENT_SUSPEND);
    pollFrame();
    sim_event(SIM_EVENT_RESUME);
    // Act
    pollFrame();
    // Assert
    CHECK(!gDsUsb.suspended);
}

// ============================================================================================ events

TEST(GivenEventWordsOfAllOnes_WhenPolled_ThenTheyAreCountedAsBadAndNotHandled)
{
    // Arrange: what EB returns when the bus answers too early
    startUsb();
    sim_event(0xFFFFFFFF);
    // Act
    pollFrame();
    // Assert
    CHECK_EQ(gDsUsb.badEvents, 1);
    CHECK_EQ(gDsUsb.setups, 0);
}

TEST(GivenAnEmptyQueue_WhenPolledWith3IdlePolls_ThenThreeReadsEndTheWindow)
{
    // Arrange
    startUsb();
    int commands = gSim.logCount;
    // Act
    dsusb_poll(24, 3);
    // Assert
    CHECK_EQ(sim_countSince(commands, 0xEB, -1), 3);
}

TEST(GivenMoreEventsThanTheLimit_WhenPolled_ThenTheRestStayQueued)
{
    // Arrange
    startUsb();
    for (int i = 0; i < 10; i++)
        sim_event(SIM_EVENT_SOF);
    // Act
    u32 processed = dsusb_poll(4, 2);
    // Assert
    CHECK_EQ(processed, 4);
    CHECK_EQ(gSim.queueCount, 6);
    CHECK_EQ(gDsUsb.sofs, 4);
}

TEST(GivenUsbStarted_WhenAWindowCloses_ThenTheControllerInterruptIsOff)
{
    // Arrange
    startUsb();
    // Act
    dsusb_poll(24, 2);
    // Assert
    CHECK(!gSim.irqEnabled);
    CHECK_EQ(sim_count(0xE8, 0x11), sim_count(0xE8, 0x12) - 1); // dsusb_start's E8 12 comes first
}

// ============================================================================================ bulk data

TEST(GivenAConfiguredDeviceWithoutDtr_WhenWriting_ThenItRefuses)
{
    // Arrange
    startUsb();
    host_enumerate(pollFrame);
    // Act
    bool written = dsusb_write("x", 1);
    // Assert
    CHECK(!written);
    CHECK_EQ(sim_transfersOn(EP_IN), 0);
}

TEST(GivenAnOpenPort_WhenWriting_ThenTheBytesGoOutOnTheInEndpoint)
{
    // Arrange
    connectUsb();
    // Act
    bool written = dsusb_write("hello", 5);
    // Assert
    CHECK(written);
    CHECK(dsusb_txBusy());
    SimTransfer* transfer = sim_lastTransfer(EP_IN);
    CHECK(transfer != NULL);
    CHECK_EQ(transfer->length, 5);
    CHECK_MEM(transfer->data, "hello", 5);
}

TEST(GivenAWriteInFlight_WhenWritingAgain_ThenItRefuses)
{
    // Arrange
    connectUsb();
    dsusb_write("a", 1);
    // Act
    bool written = dsusb_write("b", 1);
    // Assert
    CHECK(!written);
    CHECK_EQ(sim_transfersOn(EP_IN), 1);
}

TEST(GivenAWriteThePcRead_WhenWritingAgain_ThenItGoesOut)
{
    // Arrange
    connectUsb();
    dsusb_write("a", 1);
    host_takeIn();
    pollFrame();
    // Act
    bool written = dsusb_write("b", 1);
    // Assert
    CHECK(written);
    CHECK_EQ(gDsUsb.txTransfers, 1);
    CHECK_EQ(gDsUsb.txBytes, 1);
}

TEST(GivenAnOpenPort_WhenWritingMoreThan512Bytes_ThenItRefuses)
{
    // Arrange
    static const uint8_t big[513];
    connectUsb();
    // Act
    bool written = dsusb_write(big, sizeof(big));
    // Assert
    CHECK(!written);
}

TEST(GivenAReceiver_WhenThePcSendsABlock_ThenTheReceiverGetsItsBytes)
{
    // Arrange
    connectUsb();
    dsusb_onReceive = recordReceive;
    // Act
    host_sendBulk(pollFrame, "ping!", 5);
    // Assert
    CHECK_EQ(sReceiveCalls, 1);
    CHECK_EQ(sReceivedLength, 5);
    CHECK_MEM(sReceived, "ping!", 5);
    CHECK_EQ(gDsUsb.rxShort, 1);
}

TEST(GivenAReceiver_WhenThePcSendsABlock_ThenTheOutEndpointIsArmedAgain)
{
    // Arrange
    connectUsb();
    dsusb_onReceive = recordReceive;
    // Act
    host_sendBulk(pollFrame, "ping!", 5);
    // Assert
    CHECK(gSim.active[EP_OUT] != NULL);
    CHECK_EQ(gSim.active[EP_OUT]->length, 512);
}

TEST(GivenAFullReceiver_WhenThePcSendsABlock_ThenTheOutEndpointIsHeld)
{
    // Arrange
    connectUsb();
    dsusb_onReceive = recordReceive;
    dsusb_rxHold = holdRx;
    sHoldRx = 1;
    // Act
    host_sendBulk(pollFrame, "ping!", 5);
    // Assert
    CHECK(dsusb_rxIsHeld());
    CHECK(gSim.active[EP_OUT] == NULL);
    CHECK_EQ(dsusb_handoffFlags() & RA_HANDOFF_FLAG_RX_ARMED, 0);
}

TEST(GivenAHeldOutEndpoint_WhenTheHoldEnds_ThenResumingArmsItOnce)
{
    // Arrange
    connectUsb();
    dsusb_onReceive = recordReceive;
    dsusb_rxHold = holdRx;
    sHoldRx = 1;
    host_sendBulk(pollFrame, "ping!", 5);
    sHoldRx = 0;
    int arms = sim_transfersOn(EP_OUT);
    // Act
    dsusb_resumeRx();
    dsusb_resumeRx();
    // Assert: a second arm would hang the firmware
    CHECK(!dsusb_rxIsHeld());
    CHECK_EQ(sim_transfersOn(EP_OUT), arms + 1);
}

TEST(GivenAHeldOutEndpointStillFull_WhenResuming_ThenItStaysHeld)
{
    // Arrange
    connectUsb();
    dsusb_onReceive = recordReceive;
    dsusb_rxHold = holdRx;
    sHoldRx = 1;
    host_sendBulk(pollFrame, "ping!", 5);
    // Act
    dsusb_resumeRx();
    // Assert
    CHECK(dsusb_rxIsHeld());
    CHECK(gSim.active[EP_OUT] == NULL);
}

// ============================================================================================ hand-over

TEST(GivenAnOpenPortWithAWriteInFlight_WhenAskedForTheHandOverFlags_ThenAllFourAreSet)
{
    // Arrange
    connectUsb();
    dsusb_write("a", 1);
    // Act
    u32 flags = dsusb_handoffFlags();
    // Assert
    CHECK_EQ(flags, RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR | RA_HANDOFF_FLAG_RX_ARMED |
        RA_HANDOFF_FLAG_TX_BUSY);
}

TEST(GivenUsbStartedButNotConfigured_WhenAskedForTheHandOverFlags_ThenNoneIsSet)
{
    // Arrange
    startUsb();
    // Act
    u32 flags = dsusb_handoffFlags();
    // Assert
    CHECK_EQ(flags, 0);
}

TEST(GivenADeviceLeftRunning_WhenItIsAdopted_ThenItIsConfiguredWithoutInitOrNewArm)
{
    // Arrange
    static const u8 coding[7] = { 0x80, 0x25, 0, 0, 0, 0, 8 };
    gSim.open[0x81] = gSim.open[EP_OUT] = gSim.open[EP_IN] = 1;
    sim_startTransfer(EP_OUT, 512, NULL);
    // Act
    dsusb_adopt(RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR | RA_HANDOFF_FLAG_RX_ARMED, coding);
    // Assert
    CHECK(gDsUsb.started);
    CHECK(gDsUsb.configured);
    CHECK(gDsUsb.dtr);
    CHECK_EQ(sim_count(0xE8, 0x01), 0);
    CHECK_EQ(sim_transfersOn(EP_OUT), 1);
    CHECK_MEM(dsusb_lineCoding(), coding, 7);
}

TEST(GivenADeviceLeftRunningWithoutAnArmedOut_WhenItIsAdopted_ThenItArmsOut)
{
    // Arrange
    static const u8 coding[7] = { 0x00, 0xC2, 0x01, 0x00, 0, 0, 8 };
    gSim.open[0x81] = gSim.open[EP_OUT] = gSim.open[EP_IN] = 1;
    // Act
    dsusb_adopt(RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR, coding);
    // Assert
    CHECK(gSim.active[EP_OUT] != NULL);
    CHECK_EQ(sim_transfersOn(EP_OUT), 1);
}

TEST(GivenAnAdoptedDeviceThatNeverAnswered_WhenUsbStarts_ThenItIsInitialized)
{
    // Arrange: a stale record; adopting doesn't count as this boot's init
    static const u8 coding[7] = { 0x00, 0xC2, 0x01, 0x00, 0, 0, 8 };
    sim_setInits(1);
    dsusb_adopt(RA_HANDOFF_FLAG_DTR, coding);
    // Act
    bool started = dsusb_start();
    // Assert
    CHECK(started);
    CHECK_EQ(sim_count(0xE8, 0x01), 1);
    CHECK_EQ(sim_inits(), 2);
}

// ============================================================================================ helpers

static void pollFrame(void)
{
    dsusb_poll(24, 2);
    if (gSim.hung)
        FAIL("the cart firmware hung: %s", gSim.fault);
    if (gSim.irqEnabled)
        FAIL("the window ended with the controller interrupt on (no E8 12)");
}

static void startUsb(void)
{
    if (!dsusb_start())
        FAIL("USB didn't start");
}

static void connectUsb(void)
{
    startUsb();
    host_enumerate(pollFrame);
    host_openPort(pollFrame);
}

static void recordReceive(const u8* data, u32 length)
{
    memcpy(sReceived, data, length);
    sReceivedLength = length;
    sReceiveCalls++;
}

static bool holdRx(void)
{
    return sHoldRx != 0;
}

static void recordSetup(u8 bmRequestType, u8 bRequest, u16 wValue, u16 wIndex, u16 wLength)
{
    sSetupLogs++;
    sLastLoggedRequest = bRequest;
}
