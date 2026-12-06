// Unit tests of the in-game stub (pico-loader/src/rausb/rausb.c), run against the simulated cart and PC.
// rausb.c is included, so the tests see its static state; its registers are simulated (rausb_host_regs.h).
#include <stdint.h>
#include <string.h>
#include "unit.h"
#include "simcart.h"
#include "simhost.h"

// The blob brings its own memcpy/memset (no libc in it): renamed here, the tests keep the C library's.
#define memcpy rausb_memcpy
#define memset rausb_memset
#include "rausb.c"
#undef memcpy
#undef memset

#define GAME_CODE 0x45434241u // "ABCE"

static void stubFrame(void);
static void startStub(void);
static void connectStub(void);
static void leaveDeviceRunning(uint32_t handoffFlags);
static SimTransfer* nextFramePacket(void);
static void sendWatchList(uint16_t version, const uint32_t* entries, uint32_t count);
static void sendTune(uint32_t key, uint32_t value);
static void sendLongList(uint16_t version, const uint32_t* entries, uint32_t count);
static void sendDeltaList(uint16_t version, const uint32_t* entries, uint32_t count);
static void sendListBlock(uint16_t version, uint32_t index, uint32_t blocks, uint32_t total, const uint32_t* entries,
    uint32_t count, uint32_t flags);
static int applyGroupPacket(uint8_t* payload, uint32_t length, const SimTransfer* packet);
static void applyDelta(uint8_t* payload, uint32_t length, const uint8_t* data, uint32_t wire, int full);
static void sendLongListWithFlags(uint16_t version, const uint32_t* entries, uint32_t count, uint32_t flags);
static void adoptBacklogList(const uint32_t* entries, uint32_t count);
typedef struct
{
    uint32_t vblank;
    int full;
    uint32_t dataLength;
    const uint8_t* data;
} BacklogRecord;
static int backlogRecords(const SimTransfer* packet, BacklogRecord* out, int max);
static const uint32_t* lastQueuedRecord(void);
static SimTransfer* inTransferSince(int from);
static SimTransfer* inTransferBack(int back);
static void runFrames(int count);
static void checkUtf16(const uint8_t* descriptor, int length, const char* expected);

// ============================================================================================ USB start

TEST(GivenAFreshCart_WhenTheFirstFrameRuns_ThenTheInitIsCountedAndUsbStarts)
{
    // Arrange: a cart that has just powered up (no init record)
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_count(0xE8, 0x01), 1);
    CHECK_EQ(sim_inits(), 1);
    CHECK(sStarted);
    CHECK_EQ(sStage, 2);
}

TEST(GivenUsbStarted_WhenMoreFramesRun_ThenUsbIsNotStartedAgain)
{
    // Arrange
    startStub();
    // Act
    runFrames(10);
    // Assert
    CHECK_EQ(sim_count(0xE8, 0x01), 1);
    CHECK_EQ(sim_inits(), 1);
}

TEST(GivenThreeUsbStartsSincePowerUp_WhenTheGameRuns_ThenTheStubNeverStartsUsb)
{
    // Arrange
    sim_setInits(3);
    // Act
    runFrames(10);
    // Assert
    CHECK_EQ(sim_count(0xE8, 0x01), 0);
    CHECK_EQ(sim_count(0xE8, 0x11), 0);
    CHECK(sDormant);
    CHECK_EQ(sStage, 6);
    CHECK_EQ(sim_inits(), 3);
}

TEST(GivenTheInitRecordDoesntStick_WhenTheFirstFrameRuns_ThenUsbIsNotStarted)
{
    // Arrange
    gSim.readOnlyBuffer[RA_USB_INITS_EP] = 1;
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_count(0xE8, 0x01), 0);
    CHECK(sDormant);
}

TEST(GivenAFreshCart_WhenUsbStarts_ThenTheBlackBoxRecordSaysInitDone)
{
    // Arrange
    rausb_params.gameCode = GAME_CODE;
    // Act
    stubFrame();
    // Assert
    const uint32_t* record = gSim.buffers[DEBUG_EP];
    CHECK_EQ(record[0], DEBUG_MAGIC);
    CHECK_EQ(record[10], 2);
    CHECK_EQ(record[15], GAME_CODE);
}

TEST(GivenThreeEventsInAWindow_WhenTheBlackBoxIsWritten_ThenItListsTheNewestFirst)
{
    // Arrange
    startStub();
    sDebugInterval = 1;
    sim_event(SIM_EVENT_SOF | 1);
    sim_event(SIM_EVENT_SOF | 2);
    sim_event(SIM_EVENT_SOF | 3);
    // Act
    stubFrame();
    // Assert
    const uint32_t* record = gSim.buffers[DEBUG_EP];
    CHECK_EQ(record[24], SIM_EVENT_SOF | 3 | SIM_EVENT_LAST);
    CHECK_EQ(record[25], SIM_EVENT_SOF | 2);
    CHECK_EQ(record[26], SIM_EVENT_SOF | 1);
}

// ============================================================================================ hand-over

TEST(GivenTheConnectAppLeftTheDeviceRunning_WhenTheFirstFrameRuns_ThenTheStubTakesItOverWithoutUsbInit)
{
    // Arrange
    leaveDeviceRunning(RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR | RA_HANDOFF_FLAG_RX_ARMED);
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_count(0xE8, 0x01), 0);
    CHECK(sAdopted);
    CHECK(sConfigured);
    CHECK(sDtr);
    CHECK_EQ(sim_transfersOn(EP_OUT), 1); // still the Connect App's
    CHECK_EQ(sStage, 4);
}

TEST(GivenATakenOverDevice_WhenTheNextFrameRuns_ThenAFramePacketGoesOut)
{
    // Arrange
    leaveDeviceRunning(RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR | RA_HANDOFF_FLAG_RX_ARMED);
    stubFrame();
    // Act
    stubFrame();
    // Assert
    SimTransfer* packet = sim_lastTransfer(EP_IN);
    CHECK(packet != NULL);
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_MAGIC), RA_FRAME2_MAGIC);
}

TEST(GivenAHandOverWithoutAnArmedOutEndpoint_WhenTheStubTakesOver_ThenItArmsIt)
{
    // Arrange
    leaveDeviceRunning(RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR);
    // Act
    stubFrame();
    // Assert
    CHECK(gSim.active[EP_OUT] != NULL);
    CHECK_EQ(gSim.active[EP_OUT]->length, RA_BLOCK_SIZE);
    CHECK_EQ(sim_transfersOn(EP_OUT), 1);
}

TEST(GivenAHandOverWithAPacketInFlight_WhenFramesRun_ThenTheStubWaitsForItToComplete)
{
    // Arrange
    leaveDeviceRunning(RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR | RA_HANDOFF_FLAG_RX_ARMED |
        RA_HANDOFF_FLAG_TX_BUSY);
    stubFrame();
    // Act
    runFrames(3);
    // Assert
    CHECK_EQ(sim_transfersOn(EP_IN), 1); // still the Connect App's
    CHECK(sTxBusy);
}

TEST(GivenAHandOverWithALineCoding_WhenThePcAsksForTheLineCoding_ThenTheStubAnswersWithIt)
{
    // Arrange
    static const uint8_t coding9600[7] = { 0x80, 0x25, 0x00, 0x00, 0, 0, 8 };
    leaveDeviceRunning(RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR | RA_HANDOFF_FLAG_RX_ARMED);
    memcpy(rausb_params.lineCoding, coding9600, 7);
    stubFrame();
    uint8_t reply[7];
    // Act
    int length = host_controlIn(stubFrame, 0xA1, 0x21, 0, 0, 7, reply);
    // Assert
    CHECK_EQ(length, 7);
    CHECK_MEM(reply, coding9600, 7);
}

TEST(GivenATakenOverDeviceNobodyAnswers_When600WindowsPass_ThenTheStubStopsUsingUsb)
{
    // Arrange: a stale record (the DS restarted after the Connect App, which reset the controller)
    leaveDeviceRunning(RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR | RA_HANDOFF_FLAG_RX_ARMED);
    // Act
    runFrames(1 + 600);
    // Assert
    CHECK(sDormant);
    CHECK_EQ(sStage, 5);
}

TEST(GivenTheStubGaveUpOnUsb_WhenAFrameRuns_ThenItSendsNoCardCommand)
{
    // Arrange
    leaveDeviceRunning(RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR | RA_HANDOFF_FLAG_RX_ARMED);
    runFrames(1 + 600);
    int commands = gSim.logCount;
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(gSim.logCount, commands);
}

TEST(GivenATakenOverDeviceThePcReads_When700FramesPass_ThenTheStubKeepsSending)
{
    // Arrange
    leaveDeviceRunning(RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR | RA_HANDOFF_FLAG_RX_ARMED);
    gSim.hostTakesIn = 1;
    // Act
    runFrames(700);
    // Assert
    CHECK(!sDormant);
    CHECK(sSeq >= 600);
}

// ============================================================================================ when the stub may run

TEST(GivenSlot1IsMappedToTheArm9_WhenTheVBlankRuns_ThenTheStubLeavesTheCardBusAlone)
{
    // Arrange
    startStub();
    int commands = gSim.logCount;
    // Act
    rausb_frame(1);
    // Assert
    CHECK_EQ(gSim.logCount, commands);
    CHECK_EQ(sSkipOwner, 1);
}

TEST(GivenTheCardLockIsTaken_WhenTheVBlankRuns_ThenTheStubLeavesTheCardBusAlone)
{
    // Arrange
    startStub();
    int commands = gSim.logCount;
    // Act
    rausb_frame(2);
    // Assert
    CHECK_EQ(gSim.logCount, commands);
    CHECK_EQ(sSkipLock, 1);
}

TEST(GivenTheLoadersSdRoutineWasInterrupted_WhenTheVBlankRuns_ThenTheStubLeavesTheCardBusAlone)
{
    // Arrange
    startStub();
    int commands = gSim.logCount;
    // Act
    rausb_frame(3);
    // Assert
    CHECK_EQ(gSim.logCount, commands);
    CHECK_EQ(sSkipSd, 1);
    CHECK_EQ(sSkipLock, 1);
}

TEST(GivenTheGameHasACardTransferRunning_WhenTheVBlankRuns_ThenTheStubLeavesTheCardBusAlone)
{
    // Arrange
    gSimGameCardBusy = 1;
    // Act
    rausb_frame(0);
    // Assert
    CHECK_EQ(gSim.logCount, 0);
    CHECK_EQ(sSkipLock, 1);
}

TEST(GivenTheReturnDiagnosticMode_WhenTheVBlankRuns_ThenTheStubDoesNothing)
{
    // Arrange
    rausb_params.mode = RAUSB_MODE_RETURN;
    // Act
    rausb_frame(0);
    // Assert
    CHECK_EQ(gSim.logCount, 0);
    CHECK_EQ(sVblanks, 0);
}

TEST(GivenTheNoUsbDiagnosticMode_When120FramesRun_ThenOnlyTwoBlackBoxRecordsAreWritten)
{
    // Arrange
    rausb_params.mode = RAUSB_MODE_NO_USB;
    // Act
    runFrames(120);
    // Assert
    CHECK_EQ(sim_count(0xE8, -1), 0);
    CHECK_EQ(sim_countEp(0xE9, DEBUG_EP), 2);
    CHECK_EQ(gSim.buffers[DEBUG_EP][18], RAUSB_MODE_NO_USB);
}

TEST(GivenUsbStarted_WhenTheBusIsSuspended_ThenTheStubSaysSo)
{
    // Arrange
    startStub();
    sim_event(SIM_EVENT_SUSPEND);
    // Act
    stubFrame();
    // Assert
    CHECK(sSuspended);
}

TEST(GivenUsbStarted_WhenAWindowEnds_ThenTheCardIrqIsAcknowledgedAndTheCardModeRestored)
{
    // Arrange
    startStub();
    gSimAuxSpiCntHi = 0xC0;
    gSimIf = 0;
    // Act
    rausb_frame(0);
    // Assert
    CHECK_EQ(gSimAuxSpiCntHi, 0xC0);
    CHECK_EQ(gSimIf, IRQ_CARD_LINE);
    CHECK(!gSim.irqEnabled);
}

// ============================================================================================ enumeration

TEST(GivenUsbStarted_WhenThePcAsksForTheDeviceDescriptor_ThenItGetsTheDspicoraIdentity)
{
    // Arrange
    startStub();
    uint8_t descriptor[64];
    // Act
    int length = host_controlIn(stubFrame, 0x80, 6, 0x0100, 0, 64, descriptor);
    // Assert
    CHECK_EQ(length, 18);
    CHECK_EQ(descriptor[0], 18);
    CHECK_EQ(descriptor[1], 1);
    CHECK_EQ(descriptor[7], 64);
    CHECK_EQ(host_get16(descriptor + 8), RA_USB_VID);
    CHECK_EQ(host_get16(descriptor + 10), RA_USB_PID);
}

TEST(GivenUsbStarted_WhenThePcAsksForTheWholeConfiguration_ThenItComesInTwoPackets)
{
    // Arrange
    startStub();
    int pieces = sim_transfersOn(0x80);
    uint8_t descriptor[255];
    // Act
    int length = host_controlIn(stubFrame, 0x80, 6, 0x0200, 0, 255, descriptor);
    // Assert
    CHECK_EQ(length, 75);
    CHECK_EQ(host_get16(descriptor + 2), 75);
    CHECK_EQ(descriptor[4], 2); // interfaces
    CHECK_EQ(sim_transfersOn(0x80) - pieces, 2);
}

TEST(GivenUsbStarted_WhenThePcAsksForTheConfigurationHeader_ThenItGetsNineBytes)
{
    // Arrange
    startStub();
    uint8_t descriptor[9];
    // Act
    int length = host_controlIn(stubFrame, 0x80, 6, 0x0200, 0, 9, descriptor);
    // Assert
    CHECK_EQ(length, 9);
    CHECK_EQ(host_get16(descriptor + 2), 75);
}

TEST(GivenUsbStarted_WhenThePcAsksForTheLanguages_ThenItGetsEnglish)
{
    // Arrange
    startStub();
    uint8_t descriptor[255];
    // Act
    int length = host_controlIn(stubFrame, 0x80, 6, 0x0300, 0, 255, descriptor);
    // Assert
    static const uint8_t english[4] = { 4, 3, 0x09, 0x04 };
    CHECK_EQ(length, 4);
    CHECK_MEM(descriptor, english, 4);
}

TEST(GivenUsbStarted_WhenThePcAsksForString1_ThenItGetsTheManufacturer)
{
    // Arrange
    startStub();
    uint8_t descriptor[255];
    // Act
    int length = host_controlIn(stubFrame, 0x80, 6, 0x0301, 0x0409, 255, descriptor);
    // Assert
    checkUtf16(descriptor, length, "DSPicoRA");
}

TEST(GivenUsbStarted_WhenThePcAsksForString2_ThenItGetsTheProduct)
{
    // Arrange
    startStub();
    uint8_t descriptor[255];
    // Act
    int length = host_controlIn(stubFrame, 0x80, 6, 0x0302, 0x0409, 255, descriptor);
    // Assert
    checkUtf16(descriptor, length, "DSpico RA channel (DS-driven)");
}

TEST(GivenUsbStarted_WhenThePcAsksForString3_ThenItGetsTheSerialNumber)
{
    // Arrange
    startStub();
    uint8_t descriptor[255];
    // Act
    int length = host_controlIn(stubFrame, 0x80, 6, 0x0303, 0x0409, 255, descriptor);
    // Assert
    checkUtf16(descriptor, length, "RA0002");
}

TEST(GivenUsbStarted_WhenThePcAsksForString4_ThenTheDeviceStalls)
{
    // Arrange
    startStub();
    uint8_t descriptor[255];
    // Act
    int length = host_controlIn(stubFrame, 0x80, 6, 0x0304, 0x0409, 255, descriptor);
    // Assert
    CHECK_EQ(length, -1);
    CHECK_EQ(gSim.stalls[0x80], 1);
    CHECK_EQ(gSim.stalls[0x00], 1);
}

TEST(GivenUsbStarted_WhenThePcAsksForTheDeviceQualifier_ThenTheDeviceStalls)
{
    // Arrange: full speed only
    startStub();
    uint8_t descriptor[10];
    // Act
    int length = host_controlIn(stubFrame, 0x80, 6, 0x0600, 0, 10, descriptor);
    // Assert
    CHECK_EQ(length, -1);
}

TEST(GivenSetAddress_WhenTheStatusStageHasntCompleted_ThenTheAddressIsNotAppliedYet)
{
    // Arrange
    startStub();
    sim_setup(0x00, 5, 9, 0, 0);
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_count(0xE8, 0x0C), 0);
    CHECK(gSim.active[0x80] != NULL);
}

TEST(GivenSetAddress_WhenTheStatusStageCompletes_ThenTheAddressIsApplied)
{
    // Arrange
    startStub();
    sim_setup(0x00, 5, 9, 0, 0);
    stubFrame();
    sim_complete(0x80);
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(gSim.address, 9);
}

TEST(GivenUsbStarted_WhenThePcSelectsConfiguration1_ThenTheEndpointsOpenAndOutIsArmed)
{
    // Arrange
    startStub();
    // Act
    int result = host_controlNoData(stubFrame, 0x00, 9, 1, 0);
    // Assert
    CHECK_EQ(result, 0);
    CHECK(sConfigured);
    CHECK(gSim.open[EP_NOTIFY]);
    CHECK(gSim.open[EP_OUT]);
    CHECK(gSim.open[EP_IN]);
    CHECK(gSim.active[EP_OUT] != NULL);
    CHECK_EQ(gSim.active[EP_OUT]->length, RA_BLOCK_SIZE);
}

TEST(GivenAConfiguredDevice_WhenThePcSelectsConfiguration1Again_ThenNothingIsOpenedOrArmedTwice)
{
    // Arrange
    startStub();
    host_controlNoData(stubFrame, 0x00, 9, 1, 0);
    // Act
    int result = host_controlNoData(stubFrame, 0x00, 9, 1, 0);
    // Assert
    CHECK_EQ(result, 0);
    CHECK_EQ(sim_count(0xE8, 0x0D), 3);
    CHECK_EQ(sim_transfersOn(EP_OUT), 1);
}

TEST(GivenAConfiguredDevice_WhenThePcSelectsConfiguration0_ThenTheEndpointsClose)
{
    // Arrange
    startStub();
    host_controlNoData(stubFrame, 0x00, 9, 1, 0);
    // Act
    int result = host_controlNoData(stubFrame, 0x00, 9, 0, 0);
    // Assert
    CHECK_EQ(result, 0);
    CHECK_EQ(sim_count(0xE8, 0x08), 1);
    CHECK(!sConfigured);
    CHECK(!gSim.open[EP_OUT]);
}

TEST(GivenAConfiguredDevice_WhenThePcAsksForTheConfiguration_ThenItGets1)
{
    // Arrange
    startStub();
    host_controlNoData(stubFrame, 0x00, 9, 1, 0);
    uint8_t value[1];
    // Act
    int length = host_controlIn(stubFrame, 0x80, 8, 0, 0, 1, value);
    // Assert
    CHECK_EQ(length, 1);
    CHECK_EQ(value[0], 1);
}

TEST(GivenUsbStarted_WhenThePcSendsSetDescriptor_ThenTheDeviceStalls)
{
    // Arrange
    startStub();
    // Act
    int result = host_controlNoData(stubFrame, 0x00, 7, 0x0100, 0);
    // Assert
    CHECK_EQ(result, -1);
}

TEST(GivenUsbStarted_WhenThePcSendsAVendorRequest_ThenTheDeviceStalls)
{
    // Arrange
    startStub();
    uint8_t reply[4];
    // Act
    int length = host_controlIn(stubFrame, 0xC0, 1, 0, 0, 4, reply);
    // Assert
    CHECK_EQ(length, -1);
}

TEST(GivenTheLineCodingWasSet_WhenThePcReadsIt_ThenItGetsTheSameBytes)
{
    // Arrange
    static const uint8_t coding[7] = { 0x00, 0x96, 0x00, 0x00, 0, 0, 8 }; // 38400 8N1
    startStub();
    host_controlOut(stubFrame, 0x21, 0x20, 0, 0, coding, 7);
    uint8_t reply[7];
    // Act
    int length = host_controlIn(stubFrame, 0xA1, 0x21, 0, 0, 7, reply);
    // Assert
    CHECK_EQ(length, 7);
    CHECK_MEM(reply, coding, 7);
}

TEST(GivenASuspendedBus_WhenThePcSendsASetup_ThenTheStubIsNoLongerSuspended)
{
    // Arrange
    startStub();
    sim_event(SIM_EVENT_SUSPEND);
    stubFrame();
    uint8_t descriptor[64];
    // Act
    host_controlIn(stubFrame, 0x80, 6, 0x0100, 0, 64, descriptor);
    // Assert
    CHECK(!sSuspended);
}

TEST(GivenAnOpenPort_WhenTheBusIsReset_ThenNoFramePacketGoesOutUntilTheDeviceIsConfiguredAgain)
{
    // Arrange
    connectStub();
    host_takeIn();
    sim_busReset();
    stubFrame();
    int packets = sim_transfersOn(EP_IN);
    // Act
    runFrames(5);
    // Assert
    CHECK(!sConfigured);
    CHECK_EQ(sim_transfersOn(EP_IN), packets);
}

// ============================================================================================ a frame packet the host never takes

TEST(GivenAPacketUnsentForOneWindowLessThanTheLimit_WhenTheNextWindowRuns_ThenTheDeviceLeavesTheBus)
{
    // Arrange
    connectStub();
    runFrames(TX_STUCK_DEFAULT - 1 - (int)sTxBusyWindows);
    // Act
    stubFrame();
    // Assert
    CHECK(!gSim.connected);
    CHECK_EQ(sim_count(0xE8, 0x05), 1);
    CHECK(!sConfigured);
    CHECK_EQ(sStats.reconnects, 1);
}

TEST(GivenAPacketUnsentForTwoWindowsLessThanTheLimit_WhenTheNextWindowRuns_ThenTheDeviceStaysOnTheBus)
{
    // Arrange
    connectStub();
    runFrames(TX_STUCK_DEFAULT - 2 - (int)sTxBusyWindows);
    // Act
    stubFrame();
    // Assert
    CHECK(gSim.connected);
    CHECK_EQ(sim_count(0xE8, 0x05), 0);
    CHECK(sConfigured);
}

TEST(GivenTheDeviceLeftTheBus_WhenTheReconnectWindowsPass_ThenItComesBack)
{
    // Arrange
    connectStub();
    sendTune(TUNE_RECONNECT, 1);
    // Act
    runFrames(RECONNECT_WINDOWS);
    // Assert
    CHECK(gSim.connected);
    CHECK_EQ(sim_count(0xE8, 0x04), 1);
}

TEST(GivenTheDeviceLeftTheBus_WhenOneWindowLessThanTheReconnectWindowsPasses_ThenItIsStillOff)
{
    // Arrange
    connectStub();
    sendTune(TUNE_RECONNECT, 1);
    // Act
    runFrames(RECONNECT_WINDOWS - 1);
    // Assert
    CHECK(!gSim.connected);
    CHECK_EQ(sim_count(0xE8, 0x04), 0);
}

TEST(GivenTheDeviceCameBack_WhenThePcEnumeratesAndOpensThePort_ThenFramePacketsGoOutAgain)
{
    // Arrange
    connectStub();
    runFrames(TX_STUCK_DEFAULT + RECONNECT_WINDOWS);
    sim_busReset();
    host_enumerate(stubFrame);
    int packets = sim_transfersOn(EP_IN);
    // Act
    host_openPort(stubFrame);
    // Assert
    CHECK_EQ(sim_transfersOn(EP_IN), packets + 1);
    CHECK_EQ(sStats.reconnects, 1);
    CHECK_EQ(gSim.faults, 0);
}

TEST(GivenAnOpenPort_WhenTheReconnectTuneArrives_ThenTheDeviceLeavesTheBusInThatWindow)
{
    // Arrange
    connectStub();
    // Act
    sendTune(TUNE_RECONNECT, 1);
    // Assert
    CHECK(!gSim.connected);
    CHECK(!sConfigured);
    CHECK_EQ(sStats.reconnects, 1);
}

TEST(GivenThePortIsClosed_WhenAPacketStaysUnsentPastTheLimit_ThenTheDeviceStaysOnTheBus)
{
    // Arrange: the PC closed its port while the packet was going out
    connectStub();
    host_closePort(stubFrame);
    // Act
    runFrames(2 * TX_STUCK_DEFAULT);
    // Assert
    CHECK(gSim.connected);
    CHECK(sTxBusy);
}

TEST(GivenASuspendedBus_WhenAPacketStaysUnsentPastTheLimit_ThenTheDeviceStaysOnTheBus)
{
    // Arrange: the PC went to sleep
    connectStub();
    sim_event(SIM_EVENT_SUSPEND);
    // Act
    runFrames(2 * TX_STUCK_DEFAULT);
    // Assert
    CHECK(gSim.connected);
    CHECK_EQ(sim_count(0xE8, 0x05), 0);
}

TEST(GivenATxStuckTuneOf0_WhenAPacketStaysUnsentPastTheDefaultLimit_ThenTheDeviceStaysOnTheBus)
{
    // Arrange
    connectStub();
    sendTune(TUNE_TX_STUCK, 0);
    // Act
    runFrames(2 * TX_STUCK_DEFAULT);
    // Assert
    CHECK(gSim.connected);
    CHECK_EQ(sim_count(0xE8, 0x05), 0);
}

TEST(GivenThePcTakesEveryPacketAWindowLate_WhenManyWindowsRun_ThenTheDeviceStaysOnTheBus)
{
    // Arrange
    connectStub();
    // Act
    for (int i = 0; i < 2 * TX_STUCK_DEFAULT; i++)
    {
        if (i & 1)
            host_takeIn();
        stubFrame();
    }
    // Assert
    CHECK(gSim.connected);
    CHECK_EQ(sStats.reconnects, 0);
}

// ============================================================================================ frame packets

TEST(GivenAConfiguredDevice_WhenThePcOpensThePort_ThenAnEmptyFramePacketGoesOut)
{
    // Arrange
    rausb_params.gameCode = GAME_CODE;
    startStub();
    host_enumerate(stubFrame);
    // Act
    host_openPort(stubFrame);
    // Assert
    SimTransfer* packet = sim_lastTransfer(EP_IN);
    CHECK(packet != NULL);
    CHECK_EQ(packet->length, RA_FRAME_HEADER_SIZE);
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_MAGIC), RA_FRAME2_MAGIC);
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_SEQ), 1);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 0);
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_GAMECODE), GAME_CODE);
}

TEST(GivenAConfiguredDeviceWithThePortClosed_WhenFramesRun_ThenNoFramePacketGoesOut)
{
    // Arrange
    startStub();
    host_enumerate(stubFrame);
    uint32_t skipped = sSkipHost;
    // Act
    runFrames(5);
    // Assert
    CHECK_EQ(sim_transfersOn(EP_IN), 0);
    CHECK_EQ(sSkipHost - skipped, 5);
}

TEST(GivenAPacketThePcHasntRead_WhenFramesRun_ThenNoNewPacketStarts)
{
    // Arrange
    connectStub();
    int packets = sim_transfersOn(EP_IN);
    // Act
    runFrames(5);
    // Assert
    CHECK_EQ(sim_transfersOn(EP_IN), packets);
    CHECK(sTxBusy);
}

TEST(GivenThePcReadsEveryPacket_WhenTheNextPacketGoesOut_ThenItsSequenceNumberIsOneHigher)
{
    // Arrange
    connectStub();
    uint32_t firstSeq = host_get32(sim_lastTransfer(EP_IN)->data + RA_FRAME_OFS_SEQ);
    uint32_t firstFrame = host_get32(sim_lastTransfer(EP_IN)->data + RA_FRAME_OFS_FRAME);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_SEQ), firstSeq + 1);
    CHECK(host_get32(packet->data + RA_FRAME_OFS_FRAME) > firstFrame);
}

TEST(GivenAWatchList_WhenTheNextPacketGoesOut_ThenItCarriesTheWatchedBytes)
{
    // Arrange
    static const uint8_t word[4] = { 0x11, 0x22, 0x33, 0x44 };
    memcpy(sim_ram(0x02100000), word, 4);
    sim_ram(0x02100010)[0] = 0xAB;
    sim_ram(0x02100010)[1] = 0xCD;
    sim_ram(0x02100020)[0] = 0x5A;
    const uint32_t entries[] = { 0x02100000, 4, 0x02100010, 2, 0x02100020, 1 };
    connectStub();
    sendWatchList(7, entries, 3);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    static const uint8_t expected[7] = { 0x11, 0x22, 0x33, 0x44, 0xAB, 0xCD, 0x5A };
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_LIST_VERSION), 7);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 7);
    CHECK_EQ(packet->length, RA_FRAME_HEADER_SIZE + 7);
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD, expected, 7);
}

TEST(GivenAWatchEntryOf12Bytes_WhenTheNextPacketGoesOut_ThenAllBytesAreCopied)
{
    // Arrange: sizes other than 1, 2 and 4 take the block copy
    for (int i = 0; i < 12; i++)
        sim_ram(0x02100100)[i] = (uint8_t)(0xA0 + i);
    const uint32_t entries[] = { 0x02100100, 12 };
    connectStub();
    sendWatchList(1, entries, 1);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD, sim_ram(0x02100100), 12);
}

TEST(GivenEntriesAtEveryAlignment_WhenTheNextPacketGoesOut_ThenEveryByteIsCopied)
{
    // Arrange: word, halfword and byte copies, with the address and the payload offset each aligned or not, and
    // an invalid entry that has to become zeros at an odd payload offset of a buffer that still holds old bytes
    for (int i = 0; i < 0x80; i++)
        sim_ram(0x02100000)[i] = (uint8_t)(0x40 + i);
    const uint32_t entries[] = {
        0x02100000, 4,  // payload 0: one word
        0x02100012, 6,  // payload 4: halfwords (address not a multiple of 4)
        0x02100021, 3,  // payload 10: bytes (odd address)
        0x02100030, 8,  // payload 13: bytes (odd payload offset)
        0x03000000, 3,  // payload 21: zeros
        0x02100042, 2,  // payload 24: one halfword
        0x02100050, 12, // payload 26: halfwords (payload offset not a multiple of 4)
        0x02100061, 1,  // payload 38
    };
    uint8_t expected[39];
    memcpy(expected, sim_ram(0x02100000), 4);
    memcpy(expected + 4, sim_ram(0x02100012), 6);
    memcpy(expected + 10, sim_ram(0x02100021), 3);
    memcpy(expected + 13, sim_ram(0x02100030), 8);
    memset(expected + 21, 0, 3);
    memcpy(expected + 24, sim_ram(0x02100042), 2);
    memcpy(expected + 26, sim_ram(0x02100050), 12);
    memcpy(expected + 38, sim_ram(0x02100061), 1);
    connectStub();
    sendWatchList(1, entries, 8);
    memset(sBlock, 0xEE, sizeof(sBlock));
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), sizeof(expected));
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD, expected, sizeof(expected));
}

TEST(GivenChainReadsAtEverySourceAndPayloadOffset_WhenTheNextPacketGoesOut_ThenEveryByteIsCopied)
{
    // Arrange: one pointer, then reads of 1-13 bytes behind it at each source offset within a word; their sizes move
    // the payload offset round too, so the reads meet every combination (the shifted word copy and its edges)
    for (int i = 0; i < 0x800; i++)
        sim_ram(0x02100000)[i] = (uint8_t)(i * 37 + 11);
    host_put32(sim_ram(0x02000100), 0x02100000);
    uint32_t entries[2 * 60] = { 0x02000100, 4 | RA_WATCH_FLAG_SET_BASE };
    uint8_t expected[480];
    host_put32(expected, 0x02100000);
    uint32_t n = 1, length = 4;
    for (uint32_t sourceOffset = 0; sourceOffset < 4; sourceOffset++)
    {
        for (uint32_t size = 1; size <= 13; size++)
        {
            uint32_t offset = 0x20 * n + sourceOffset;
            entries[2 * n] = offset;
            entries[2 * n + 1] = size | RA_WATCH_FLAG_RELATIVE;
            memcpy(expected + length, sim_ram(0x02100000 + offset), size);
            n++, length += size;
        }
    }
    connectStub();
    sendLongList(12, entries, n);
    memset(sBlock, 0xEE, sizeof(sBlock));
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), length);
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD, expected, length);
}

TEST(GivenLongChainReadsAtEverySourceAndPayloadOffset_WhenTheNextPacketGoesOut_ThenEveryByteIsCopied)
{
    // Arrange: reads of 17-21 bytes (lead bytes, four-word bursts, a single word, tail bytes) at each source offset;
    // their sizes move the payload offset round, so word-aligned and shifted copies both come up at every edge
    for (int i = 0; i < 0x800; i++)
        sim_ram(0x02100000)[i] = (uint8_t)(i * 53 + 7);
    host_put32(sim_ram(0x02000100), 0x02100000);
    uint32_t entries[2 * 40] = { 0x02000100, 4 | RA_WATCH_FLAG_SET_BASE };
    uint8_t expected[480];
    host_put32(expected, 0x02100000);
    uint32_t n = 1, length = 4;
    for (uint32_t sourceOffset = 0; sourceOffset < 4; sourceOffset++)
    {
        for (uint32_t size = 17; size <= 21; size++)
        {
            uint32_t offset = 0x40 * n + sourceOffset;
            entries[2 * n] = offset;
            entries[2 * n + 1] = size | RA_WATCH_FLAG_RELATIVE;
            memcpy(expected + length, sim_ram(0x02100000 + offset), size);
            n++, length += size;
        }
    }
    connectStub();
    sendLongList(12, entries, n);
    memset(sBlock, 0xEE, sizeof(sBlock));
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), length);
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD, expected, length);
}

TEST(GivenSmallValuesAtAlignedAddressesButOddPayloadOffsets_WhenTheNextPacketGoesOut_ThenEveryByteIsCopied)
{
    // Arrange: a 1-, 2- or 4-byte value takes a single load and store only where both sides allow it; aligned
    // addresses that land at odd payload offsets must take the general copy
    for (int i = 0; i < 0x80; i++)
        sim_ram(0x02100000)[i] = (uint8_t)(0x40 + i);
    const uint32_t entries[] = {
        0x02100061, 1,  // payload 0
        0x02100000, 4,  // payload 1: word-aligned address, odd offset
        0x02100010, 2,  // payload 5: odd offset
        0x02100020, 4,  // payload 7: odd offset
        0x02100032, 2,  // payload 11: odd offset
        0x02100041, 1,  // payload 13
        0x02100044, 2,  // payload 14: halfword
        0x02100048, 4,  // payload 16: word
        0x02100052, 4,  // payload 20: offset aligned, address only halfword aligned
    };
    uint8_t expected[24];
    memcpy(expected, sim_ram(0x02100061), 1);
    memcpy(expected + 1, sim_ram(0x02100000), 4);
    memcpy(expected + 5, sim_ram(0x02100010), 2);
    memcpy(expected + 7, sim_ram(0x02100020), 4);
    memcpy(expected + 11, sim_ram(0x02100032), 2);
    memcpy(expected + 13, sim_ram(0x02100041), 1);
    memcpy(expected + 14, sim_ram(0x02100044), 2);
    memcpy(expected + 16, sim_ram(0x02100048), 4);
    memcpy(expected + 20, sim_ram(0x02100052), 4);
    connectStub();
    sendWatchList(1, entries, 9);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), sizeof(expected));
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD, expected, sizeof(expected));
}

TEST(GivenAWatchEntryOf42Bytes_WhenTheNextPacketGoesOut_ThenAllBytesAreCopied)
{
    // Arrange: two 16-byte bursts, two words, a halfword
    for (int i = 0; i < 42; i++)
        sim_ram(0x02100100)[i] = (uint8_t)(0x10 + i);
    const uint32_t entries[] = { 0x02100100, 42 };
    connectStub();
    sendWatchList(1, entries, 1);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 42);
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD, sim_ram(0x02100100), 42);
}

TEST(GivenAddressesOutsideMainRam_WhenTheNextPacketGoesOut_ThenTheirBytesAreZeros)
{
    // Arrange: below main RAM, crossing its end, past its end
    sim_ram(0x02FFFFFE)[0] = 0xAA;
    sim_ram(0x02FFFFFE)[1] = 0xAA;
    const uint32_t entries[] = { 0x01FFFFFC, 4, 0x02FFFFFE, 4, 0x03000000, 2 };
    connectStub();
    sendWatchList(1, entries, 3);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    static const uint8_t zeros[10] = { 0 };
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 10);
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD, zeros, 10);
}

TEST(GivenTheInfoBlockIsWatched_WhenTheNextPacketGoesOut_ThenItCarriesTheGameAndItsHash)
{
    // Arrange
    static const uint8_t hash[16] = { 0x0f, 0x1e, 0x2d, 0x3c, 0x4b, 0x5a, 0x69, 0x78, 0x87, 0x96, 0xa5, 0xb4,
                                      0xc3, 0xd2, 0xe1, 0xf0 };
    rausb_params.gameCode = GAME_CODE;
    rausb_params.romHashValid = 1;
    memcpy(rausb_params.romHash, hash, 16);
    const uint32_t entries[] = { RA_INFO_VADDR, RA_INFO_SIZE };
    connectStub();
    sendWatchList(1, entries, 1);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    const uint8_t* info = packet->data + RA_FRAME_OFS_PAYLOAD;
    CHECK_EQ(host_get32(info + RA_INFO_OFS_MAGIC), RA_INFO_MAGIC);
    CHECK_EQ(host_get16(info + RA_INFO_OFS_PROTOCOL), RA_STOCK_PROTOCOL_VERSION);
    CHECK_EQ(host_get16(info + RA_INFO_OFS_FEATURES), RA_INFO_FEATURE_HASH | RA_INFO_FEATURE_CHAINS |
        RA_INFO_FEATURE_SHORT_BLOCK | RA_INFO_FEATURE_STATS | RA_INFO_FEATURE_TX_WAIT | RA_INFO_FEATURE_LONG_LISTS |
        RA_INFO_FEATURE_INDEX | RA_INFO_FEATURE_DELTA | RA_INFO_FEATURE_MASKED_BASE | RA_INFO_FEATURE_BACKLOG);
    CHECK_EQ(host_get32(info + RA_INFO_OFS_GAMECODE), GAME_CODE);
    CHECK_MEM(info + RA_INFO_OFS_HASH, hash, 16);
    CHECK_EQ(host_get32(info + RA_INFO_OFS_STUB_VERSION), RA_STUB_VERSION);
}

TEST(GivenNoHashAndCheatsLeftOut_WhenTheInfoBlockGoesOut_ThenItsFeaturesSaySo)
{
    // Arrange
    rausb_params.romHashValid = 0;
    rausb_params.cheatsOff = 1;
    const uint32_t entries[] = { RA_INFO_VADDR + RA_INFO_OFS_FEATURES, 2 };
    connectStub();
    sendWatchList(1, entries, 1);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD), RA_INFO_FEATURE_CHAINS | RA_INFO_FEATURE_SHORT_BLOCK |
        RA_INFO_FEATURE_STATS | RA_INFO_FEATURE_TX_WAIT | RA_INFO_FEATURE_LONG_LISTS | RA_INFO_FEATURE_INDEX |
        RA_INFO_FEATURE_DELTA | RA_INFO_FEATURE_MASKED_BASE | RA_INFO_FEATURE_BACKLOG | RA_INFO_FEATURE_CHEATS_OFF);
}

TEST(GivenAnEntryRunningPastTheInfoBlock_WhenTheNextPacketGoesOut_ThenItsBytesAreZeros)
{
    // Arrange
    const uint32_t entries[] = { RA_INFO2_VADDR + RA_INFO2_SIZE - 2, 4 };
    connectStub();
    sendWatchList(1, entries, 1);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD), 0);
}

TEST(GivenTheStatisticsBlockIsWatched_WhenTheNextPacketGoesOut_ThenItStartsWithItsMagic)
{
    // Arrange
    const uint32_t entries[] = { RAUSB_STATS_VADDR, 4 };
    connectStub();
    sendWatchList(1, entries, 1);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD), RAUSB_STATS_MAGIC);
}

TEST(GivenTheStatisticsBlockIsWatched_WhenTheNextPacketGoesOut_ThenItSaysWhereTheHotCodeRuns)
{
    // Arrange
    const uint32_t entries[] = { RAUSB_STATS_VADDR + 0x60, 4 };
    connectStub();
    sendWatchList(1, entries, 1);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD), (uint32_t)cardWrite512 & ~1u);
}

TEST(GivenAPointerChain_WhenTheNextPacketGoesOut_ThenTheValueBehindThePointerIsSent)
{
    // Arrange
    host_put32(sim_ram(0x02200000), 0x02300000);
    host_put32(sim_ram(0x02300010), 0xDEADBEEF);
    const uint32_t entries[] = { 0x02200000, 4 | RA_WATCH_FLAG_SET_BASE, 0x10, 4 | RA_WATCH_FLAG_RELATIVE };
    connectStub();
    sendWatchList(1, entries, 2);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD), 0x02300000);
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 4), 0xDEADBEEF);
}

TEST(GivenATwoLevelPointerChain_WhenTheNextPacketGoesOut_ThenTheValueAtTheEndIsSent)
{
    // Arrange
    host_put32(sim_ram(0x02200000), 0x02300000);
    host_put32(sim_ram(0x02300008), 0x02400000);
    host_put32(sim_ram(0x02400004), 0x12345678);
    const uint32_t entries[] = {
        0x02200000, 4 | RA_WATCH_FLAG_SET_BASE,
        0x08, 4 | RA_WATCH_FLAG_RELATIVE | RA_WATCH_FLAG_SET_BASE,
        0x04, 4 | RA_WATCH_FLAG_RELATIVE,
    };
    connectStub();
    sendWatchList(1, entries, 3);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 8), 0x12345678);
}

TEST(GivenAPointerAtAnOddPayloadOffset_WhenTheNextPacketGoesOut_ThenTheValueBehindItIsSent)
{
    // Arrange: the 1-byte entry first puts the pointer at payload offset 1
    host_put32(sim_ram(0x02200000), 0x02300000);
    host_put32(sim_ram(0x02300010), 0xDEADBEEF);
    const uint32_t entries[] = {
        0x02100000, 1,
        0x02200000, 4 | RA_WATCH_FLAG_SET_BASE,
        0x10, 4 | RA_WATCH_FLAG_RELATIVE,
    };
    connectStub();
    sendWatchList(1, entries, 3);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 5), 0xDEADBEEF);
}

TEST(GivenAPointerOutsideMainRam_WhenTheNextPacketGoesOut_ThenTheRelativeEntryIsZeros)
{
    // Arrange: a null pointer in the game
    host_put32(sim_ram(0x02200000), 0);
    const uint32_t entries[] = { 0x02200000, 4 | RA_WATCH_FLAG_SET_BASE, 0x10, 4 | RA_WATCH_FLAG_RELATIVE };
    connectStub();
    sendWatchList(1, entries, 2);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 4), 0);
}

TEST(GivenASetBaseEntryOfTwoBytes_WhenTheNextPacketGoesOut_ThenTheRelativeEntryIsZeros)
{
    // Arrange
    host_put32(sim_ram(0x02200000), 0x02300000);
    host_put32(sim_ram(0x02300010), 0xDEADBEEF);
    const uint32_t entries[] = { 0x02200000, 2 | RA_WATCH_FLAG_SET_BASE, 0x10, 4 | RA_WATCH_FLAG_RELATIVE };
    connectStub();
    sendWatchList(1, entries, 2);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 2), 0);
}

TEST(GivenANullPointerWithA25BitMask_WhenTheNextPacketGoesOut_ThenTheRelativeEntryReadsTheStartOfMainRam)
{
    // Arrange: a null pointer, read as "& 0x1FFFFFF": an emulator reads RA 0x10, DS 0x02000010
    host_put32(sim_ram(0x02200000), 0);
    host_put32(sim_ram(0x02000010), 0xE7FFDEFF);
    const uint32_t entries[] = {
        0x02200000, 4 | RA_WATCH_FLAG_SET_BASE | (25 << RA_WATCH_BASE_BITS_SHIFT),
        0x10, 4 | RA_WATCH_FLAG_RELATIVE,
    };
    connectStub();
    sendWatchList(1, entries, 2);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 4), 0xE7FFDEFF);
}

TEST(GivenAPointerAbove4MiBWithA22BitMask_WhenTheNextPacketGoesOut_ThenTheRelativeEntryReadsTheMaskedAddress)
{
    // Arrange: 0x027E1000 & 0x3FFFFF is RA 0x3E1000, DS 0x023E1000
    host_put32(sim_ram(0x02200000), 0x027E1000);
    host_put32(sim_ram(0x023E1010), 0x11223344);
    host_put32(sim_ram(0x027E1010), 0x55667788);
    const uint32_t entries[] = {
        0x02200000, 4 | RA_WATCH_FLAG_SET_BASE | (22 << RA_WATCH_BASE_BITS_SHIFT),
        0x10, 4 | RA_WATCH_FLAG_RELATIVE,
    };
    connectStub();
    sendWatchList(1, entries, 2);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 4), 0x11223344);
}

TEST(GivenAnUnmaskedPointerWithAWrappingOffset_WhenTheNextPacketGoesOut_ThenTheRelativeEntryReadsThePointedValue)
{
    // Arrange: RA address 0x02300000 + 0xFE000010 = 0x300010, DS 0x02300010
    host_put32(sim_ram(0x02200000), 0x02300000);
    host_put32(sim_ram(0x02300010), 0xCAFEF00D);
    const uint32_t entries[] = {
        0x02200000, 4 | RA_WATCH_FLAG_SET_BASE | (32 << RA_WATCH_BASE_BITS_SHIFT),
        0xFE000010, 4 | RA_WATCH_FLAG_RELATIVE,
    };
    connectStub();
    sendWatchList(1, entries, 2);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 4), 0xCAFEF00D);
}

TEST(GivenANullUnmaskedPointerWithAWrappingOffset_WhenTheNextPacketGoesOut_ThenTheRelativeEntryIsZeros)
{
    // Arrange: RA address 0xFE000010 is outside the DS map, so an emulator reads 0 too
    host_put32(sim_ram(0x02200000), 0);
    host_put32(sim_ram(0x02000010), 0xE7FFDEFF);
    const uint32_t entries[] = {
        0x02200000, 4 | RA_WATCH_FLAG_SET_BASE | (32 << RA_WATCH_BASE_BITS_SHIFT),
        0xFE000010, 4 | RA_WATCH_FLAG_RELATIVE,
    };
    connectStub();
    sendWatchList(1, entries, 2);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 4), 0);
}

TEST(GivenAMaskedPointerReadFromOutsideMainRam_WhenTheNextPacketGoesOut_ThenTheRelativeEntryIsZeros)
{
    // Arrange: the pointer itself can't be read, so there is no base to mask
    host_put32(sim_ram(0x02000010), 0xE7FFDEFF);
    const uint32_t entries[] = {
        0x01000000, 4 | RA_WATCH_FLAG_SET_BASE | (25 << RA_WATCH_BASE_BITS_SHIFT),
        0x10, 4 | RA_WATCH_FLAG_RELATIVE,
    };
    connectStub();
    sendWatchList(1, entries, 2);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 4), 0);
}

TEST(GivenATwoLevelChainWhoseFirstPointerIsNull_WhenTheNextPacketGoesOut_ThenTheSecondPointerIsReadFromTheStartOfRam)
{
    // Arrange: the second pointer comes from DS 0x02000008 (the game's code there); its masked value leads on
    host_put32(sim_ram(0x02200000), 0);
    host_put32(sim_ram(0x02000008), 0xEB012340);
    host_put32(sim_ram(0x02012344), 0x0BADF00D);
    const uint32_t entries[] = {
        0x02200000, 4 | RA_WATCH_FLAG_SET_BASE | (25 << RA_WATCH_BASE_BITS_SHIFT),
        0x08, 4 | RA_WATCH_FLAG_RELATIVE | RA_WATCH_FLAG_SET_BASE | (22 << RA_WATCH_BASE_BITS_SHIFT),
        0x04, 4 | RA_WATCH_FLAG_RELATIVE,
    };
    connectStub();
    sendWatchList(1, entries, 3);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert: 0xEB012340 & 0x3FFFFF = RA 0x12340, + 4
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 8), 0x0BADF00D);
}

TEST(GivenAnIndexedPointer_WhenTheNextPacketGoesOut_ThenTheValueBehindThePickedPointerIsSent)
{
    // Arrange: slot 2 of a pointer table; the slot number sits behind a pointer of its own
    host_put32(sim_ram(0x02200000), 0x02210000);
    sim_ram(0x02210005)[0] = 2;
    host_put32(sim_ram(0x02200004), 0x02300000);
    host_put32(sim_ram(0x02300008), 0x02400000);
    host_put32(sim_ram(0x02400010), 0xCAFEF00D);
    const uint32_t entries[] = {
        0x02200000, 4 | RA_WATCH_FLAG_SET_BASE,
        0x05, 1 | RA_WATCH_FLAG_RELATIVE | RA_WATCH_FLAG_KEEP_INDEX,
        0x02200004, 4 | RA_WATCH_FLAG_SET_BASE,
        4, RA_WATCH_FLAG_ADD_INDEX,
        0x00, 4 | RA_WATCH_FLAG_RELATIVE | RA_WATCH_FLAG_SET_BASE,
        0x10, 4 | RA_WATCH_FLAG_RELATIVE,
    };
    connectStub();
    sendWatchList(1, entries, 6);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert: the ADD_INDEX entry adds no bytes
    const uint8_t* payload = packet->data + RA_FRAME_OFS_PAYLOAD;
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 4 + 1 + 4 + 4 + 4);
    CHECK_EQ(payload[4], 2);
    CHECK_EQ(host_get32(payload + 9), 0x02400000);
    CHECK_EQ(host_get32(payload + 13), 0xCAFEF00D);
}

TEST(GivenAnIndexReadThroughAnInvalidPointer_WhenTheNextPacketGoesOut_ThenTheIndexedEntriesAreZeros)
{
    // Arrange: the slot's pointer is null, so there is no index
    host_put32(sim_ram(0x02200000), 0);
    host_put32(sim_ram(0x02200004), 0x02300000);
    host_put32(sim_ram(0x02300000), 0x02400000);
    host_put32(sim_ram(0x02400010), 0xCAFEF00D);
    const uint32_t entries[] = {
        0x02200000, 4 | RA_WATCH_FLAG_SET_BASE,
        0x05, 1 | RA_WATCH_FLAG_RELATIVE | RA_WATCH_FLAG_KEEP_INDEX,
        0x02200004, 4 | RA_WATCH_FLAG_SET_BASE,
        4, RA_WATCH_FLAG_ADD_INDEX,
        0x00, 4 | RA_WATCH_FLAG_RELATIVE | RA_WATCH_FLAG_SET_BASE,
    };
    connectStub();
    sendWatchList(1, entries, 5);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 9), 0);
}

TEST(GivenATwoByteIndex_WhenTheNextPacketGoesOut_ThenTheBaseMovesByIndexTimesTheScale)
{
    // Arrange: index 0x0102, scale 0x10
    host_put16(sim_ram(0x02100000), 0x0102);
    host_put32(sim_ram(0x02200000), 0x02300000);
    host_put32(sim_ram(0x02301020), 0x55667788);
    const uint32_t entries[] = {
        0x02100000, 2 | RA_WATCH_FLAG_KEEP_INDEX,
        0x02200000, 4 | RA_WATCH_FLAG_SET_BASE,
        0x10, RA_WATCH_FLAG_ADD_INDEX,
        0x00, 4 | RA_WATCH_FLAG_RELATIVE,
    };
    connectStub();
    sendWatchList(1, entries, 4);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 6), 0x55667788);
}

TEST(GivenPointersAtEverySourceAndPayloadOffset_WhenTheNextPacketGoesOut_ThenEachLeadsToItsValue)
{
    // Arrange: each pointer is read at source offset 0-3 within its word and lands at payload offset 0-3 (the filler
    // before it moves the payload round), so the base comes from every load and store split of a 4-byte value
    uint32_t entries[2 * 48];
    uint8_t expected[480];
    uint32_t n = 0, length = 0, value = 0x11223344;
    for (uint32_t sourceOffset = 0; sourceOffset < 4; sourceOffset++)
    {
        for (uint32_t filler = 1; filler <= 4; filler++)
        {
            uint32_t pointerAt = 0x02200000 + 0x10 * n + sourceOffset;
            uint32_t target = 0x02300000 + 0x100 * n;
            host_put32(sim_ram(pointerAt), target);
            host_put32(sim_ram(target + 0x20), value);
            entries[2 * n] = 0x02100000;
            entries[2 * n + 1] = filler;
            entries[2 * n + 2] = pointerAt;
            entries[2 * n + 3] = 4 | RA_WATCH_FLAG_SET_BASE;
            entries[2 * n + 4] = 0x20;
            entries[2 * n + 5] = 4 | RA_WATCH_FLAG_RELATIVE;
            memcpy(expected + length, sim_ram(0x02100000), filler);
            host_put32(expected + length + filler, target);
            host_put32(expected + length + filler + 4, value);
            n += 3, length += filler + 8, value += 0x01010101;
        }
    }
    connectStub();
    sendLongList(12, entries, n);
    memset(sBlock, 0xEE, sizeof(sBlock));
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), length);
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD, expected, length);
}

TEST(GivenIndexesOfOneAndTwoBytesAtOddOffsets_WhenTheNextPacketGoesOut_ThenTheBaseMovesByEach)
{
    // Arrange: a 2-byte index at an odd address and payload offset, then a 1-byte one; both pick from the same table
    sim_ram(0x02100000)[0] = 0x99;
    host_put16(sim_ram(0x02100011), 0x0003); // index 3, odd address
    sim_ram(0x02100021)[0] = 0x05;           // index 5
    host_put32(sim_ram(0x02200000), 0x02300000);
    host_put32(sim_ram(0x02300030), 0x0A0B0C0D); // 3 * 0x10
    host_put32(sim_ram(0x02300050), 0x01020304); // 5 * 0x10
    const uint32_t entries[] = {
        0x02100000, 1,
        0x02100011, 2 | RA_WATCH_FLAG_KEEP_INDEX,  // payload 1
        0x02200000, 4 | RA_WATCH_FLAG_SET_BASE,   // payload 3
        0x10, RA_WATCH_FLAG_ADD_INDEX,
        0x00, 4 | RA_WATCH_FLAG_RELATIVE,         // payload 7
        0x02100021, 1 | RA_WATCH_FLAG_KEEP_INDEX,  // payload 11
        0x02200000, 4 | RA_WATCH_FLAG_SET_BASE,   // payload 12
        0x10, RA_WATCH_FLAG_ADD_INDEX,
        0x00, 4 | RA_WATCH_FLAG_RELATIVE,         // payload 16
    };
    connectStub();
    sendLongList(1, entries, 9);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 7), 0x0A0B0C0D);
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 16), 0x01020304);
}

TEST(GivenAnAddIndexWithASizeOnTheWire_WhenTheNextPacketGoesOut_ThenItStillAddsNoBytes)
{
    // Arrange
    sim_ram(0x02100000)[0] = 1;
    sim_ram(0x02100001)[0] = 0x77;
    const uint32_t entries[] = {
        0x02100000, 1 | RA_WATCH_FLAG_KEEP_INDEX,
        4, 8 | RA_WATCH_FLAG_ADD_INDEX,
        0x02100001, 1,
    };
    connectStub();
    sendWatchList(1, entries, 3);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 2);
    CHECK_EQ(packet->data[RA_FRAME_OFS_PAYLOAD + 1], 0x77);
}

TEST(GivenAnIndexKeptInGroup0_WhenGroup1IsBuilt_ThenItsIndexStartsInvalid)
{
    // Arrange
    sim_ram(0x02100000)[0] = 1;
    host_put32(sim_ram(0x02200000), 0x02300000);
    host_put32(sim_ram(0x02300000), 0x11111111);
    host_put32(sim_ram(0x02300004), 0x22222222);
    const uint32_t entries[] = {
        0x02100000, 1 | RA_WATCH_FLAG_KEEP_INDEX,
        0x02200000, 4 | RA_WATCH_FLAG_SET_BASE | RA_WATCH_FLAG_GROUP,
        4, RA_WATCH_FLAG_ADD_INDEX,
        0x00, 4 | RA_WATCH_FLAG_RELATIVE,
    };
    connectStub();
    sendLongList(12, entries, 4);
    host_takeIn();
    gSim.hostTakesIn = 1;
    // Act
    stubFrame();
    // Assert: group 1 is the newest packet; its relative read has no base
    SimTransfer* packet = inTransferBack(0);
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], 1);
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD + 4), 0);
}

TEST(GivenARelativeEntryWithoutABase_WhenTheNextPacketGoesOut_ThenItIsZeros)
{
    // Arrange
    host_put32(sim_ram(0x02000010), 0x11111111);
    const uint32_t entries[] = { 0x02000010, 4 | RA_WATCH_FLAG_RELATIVE };
    connectStub();
    sendWatchList(1, entries, 1);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD), 0);
}

TEST(GivenAListLongerThanThePayload_WhenTheNextPacketGoesOut_ThenItIsCutAt480Bytes)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 300, 0x02200000, 300, 0x02300000, 4 };
    connectStub();
    sendWatchList(1, entries, 3);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), RA_FRAME_PAYLOAD_MAX);
    CHECK_EQ(packet->length, RA_BLOCK_SIZE);
}

TEST(GivenACountLargerThanTheBlock_WhenTheNextPacketGoesOut_ThenOnlyTheEntriesInTheBlockAreSent)
{
    // Arrange
    uint8_t block[8 + 2 * 8];
    host_put32(block + RA_WATCH_OFS_MAGIC, RA_WATCH_MAGIC);
    host_put16(block + RA_WATCH_OFS_VERSION, 4);
    host_put16(block + RA_WATCH_OFS_COUNT, 5);
    host_put32(block + 8, 0x02100000);
    host_put32(block + 12, 4);
    host_put32(block + 16, 0x02100010);
    host_put32(block + 20, 2);
    connectStub();
    host_sendBulk(stubFrame, block, sizeof(block));
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 6);
}

TEST(GivenABlockWithAnUnknownMagic_WhenItArrives_ThenTheWatchListStays)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 4 };
    uint8_t unknown[16] = { 0 };
    host_put32(unknown, 0x12345678);
    connectStub();
    sendWatchList(3, entries, 1);
    host_sendBulk(stubFrame, unknown, sizeof(unknown));
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_LIST_VERSION), 3);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 4);
}

TEST(GivenAnOpenPort_WhenAWatchBlockArrives_ThenTheOutEndpointIsArmedAgain)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 4 };
    connectStub();
    // Act
    sendWatchList(1, entries, 1);
    // Assert
    CHECK(gSim.active[EP_OUT] != NULL);
    CHECK_EQ(gSim.active[EP_OUT]->length, RA_BLOCK_SIZE);
    CHECK_EQ(sim_transfersOn(EP_OUT), 2);
}

TEST(GivenAnOpenPort_WhenABlockShorterThanAHeaderArrives_ThenItIsIgnoredAndOutIsArmedAgain)
{
    // Arrange
    uint8_t shortBlock[4] = { 0 };
    host_put32(shortBlock, RA_WATCH_MAGIC);
    connectStub();
    // Act
    host_sendBulk(stubFrame, shortBlock, sizeof(shortBlock));
    // Assert
    CHECK_EQ(sListVersion, 0);
    CHECK(gSim.active[EP_OUT] != NULL);
}

TEST(GivenAnEmptyWatchList_WhenTheNextPacketGoesOut_ThenItHasNoPayload)
{
    // Arrange
    connectStub();
    sendWatchList(9, NULL, 0);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_LIST_VERSION), 9);
    CHECK_EQ(packet->length, RA_FRAME_HEADER_SIZE);
}

// ============================================================================================ long lists and groups

TEST(GivenTheSecondInfoBlockIsWatched_WhenTheNextPacketGoesOut_ThenItSaysWhatAListMayHold)
{
    // Arrange
    const uint32_t entries[] = { RA_INFO2_VADDR, RA_INFO2_SIZE };
    connectStub();
    sendWatchList(1, entries, 1);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    const uint8_t* info2 = packet->data + RA_FRAME_OFS_PAYLOAD;
    CHECK_EQ(host_get16(info2 + RA_INFO2_OFS_MAX_ENTRIES), RAUSB_MAX_ENTRIES);
    CHECK_EQ(host_get16(info2 + RA_INFO2_OFS_MAX_GROUPS), RAUSB_MAX_GROUPS);
    CHECK_EQ(host_get16(info2 + RA_INFO2_OFS_GROUP_PAYLOAD), RA_FRAME_PAYLOAD_MAX);
    CHECK_EQ(host_get16(info2 + RA_INFO2_OFS_WINDOW_LINES), WINDOW_LINES_DEFAULT);
    CHECK_EQ(host_get16(info2 + RA_INFO2_OFS_TX_WAIT), TX_WAIT_DEFAULT);
    CHECK_EQ(host_get16(info2 + RA_INFO2_OFS_DELTA_BYTES), RAUSB_HASH_BYTES);
    CHECK_EQ(host_get16(info2 + RA_INFO2_OFS_BACKLOG_BYTES), RAUSB_BACKLOG_BYTES);
}

TEST(GivenAWindowLinesTune_WhenTheSecondInfoBlockGoesOut_ThenItHasTheNewLimit)
{
    // Arrange
    const uint32_t entries[] = { RA_INFO2_VADDR + RA_INFO2_OFS_WINDOW_LINES, 2 };
    connectStub();
    sendWatchList(1, entries, 1);
    sendTune(TUNE_WINDOW_LINES, 20);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD), 20);
    CHECK_EQ(sStats.windowLines, 20);
}

TEST(GivenAListOf70EntriesInTwoBlocks_WhenBothHaveArrived_ThenTheNextPacketCarriesAll70Bytes)
{
    // Arrange
    uint32_t entries[2 * 70];
    for (int i = 0; i < 70; i++)
    {
        sim_ram(0x02100000 + 2 * i)[0] = (uint8_t)(i + 1);
        entries[2 * i] = 0x02100000 + 2 * i;
        entries[2 * i + 1] = 1;
    }
    connectStub();
    sendLongList(12, entries, 70);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_MAGIC), RA_FRAME3_MAGIC);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_LIST_VERSION), 12);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 70);
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], 0);
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUPS], 1);
    CHECK_EQ(host_get16(packet->data + RA_FRAME3_OFS_LOADING), 0);
    CHECK_EQ(packet->data[RA_FRAME_OFS_PAYLOAD], 1);
    CHECK_EQ(packet->data[RA_FRAME_OFS_PAYLOAD + 69], 70);
}

TEST(GivenTheFirstOfTwoBlocks_WhenTheNextPacketGoesOut_ThenItHasNoPayloadAndSaysHowFarTheListIs)
{
    // Arrange
    uint32_t entries[2 * 70];
    for (int i = 0; i < 70; i++)
    {
        entries[2 * i] = 0x02100000 + i;
        entries[2 * i + 1] = 1;
    }
    connectStub();
    sendWatchList(3, entries, 1);
    sendListBlock(12, 0, 2, 70, entries, RA_WATCH2_BLOCK_ENTRIES, 0);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_MAGIC), RA_FRAME3_MAGIC);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_LIST_VERSION), 0);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 0);
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUPS], 0);
    CHECK_EQ(host_get16(packet->data + RA_FRAME3_OFS_LOADING), 12);
    CHECK_EQ(packet->data[RA_FRAME3_OFS_LOADED], 1);
    CHECK_EQ(packet->data[RA_FRAME3_OFS_LOAD_BLOCKS], 2);
}

TEST(GivenAListArriving_WhenABlockOfANewerListArrives_ThenTheLoadingStartsOver)
{
    // Arrange
    uint32_t entries[2 * 70];
    for (int i = 0; i < 70; i++)
    {
        entries[2 * i] = 0x02100000 + i;
        entries[2 * i + 1] = 1;
    }
    connectStub();
    sendListBlock(12, 0, 2, 70, entries, RA_WATCH2_BLOCK_ENTRIES, 0);
    sendListBlock(13, 0, 2, 70, entries, RA_WATCH2_BLOCK_ENTRIES, 0);
    // Act
    sendListBlock(12, 1, 2, 70, entries + 2 * RA_WATCH2_BLOCK_ENTRIES, 70 - RA_WATCH2_BLOCK_ENTRIES, 0);
    // Assert
    CHECK_EQ(sListVersion, 0);
    CHECK_EQ(sLoadingVersion, 12);
    CHECK_EQ(sLoadedBlocks, 1);
}

TEST(GivenABlockThatIsntTheLastButNotFull_WhenItArrives_ThenItIsIgnored)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 4 };
    connectStub();
    sendWatchList(3, entries, 1);
    // Act
    sendListBlock(12, 0, 2, 63, entries, 1, 0);
    // Assert
    CHECK_EQ(sListVersion, 3);
    CHECK_EQ(sLoadingVersion, 0);
}

TEST(GivenAListLongerThanTheStubHolds_WhenItsFirstBlockArrives_ThenItIsIgnored)
{
    // Arrange
    uint32_t entries[2 * RA_WATCH2_BLOCK_ENTRIES];
    for (int i = 0; i < RA_WATCH2_BLOCK_ENTRIES; i++)
    {
        entries[2 * i] = 0x02100000 + i;
        entries[2 * i + 1] = 1;
    }
    connectStub();
    sendWatchList(3, entries, 1);
    // Act
    sendListBlock(12, 0, RAUSB_LIST_BLOCKS + 1, RAUSB_MAX_ENTRIES + 1, entries, RA_WATCH2_BLOCK_ENTRIES, 0);
    // Assert
    CHECK_EQ(sListVersion, 3);
    CHECK_EQ(sLoadingVersion, 0);
}

TEST(GivenAListArriving_WhenAWindowRuns_ThenItWaitsForTheNextBlock)
{
    // Arrange
    uint32_t entries[2 * 70];
    for (int i = 0; i < 70; i++)
    {
        entries[2 * i] = 0x02100000 + i;
        entries[2 * i + 1] = 1;
    }
    connectStub();
    uint32_t lines = sStats.rxWaitLines;
    // Act
    sendListBlock(12, 0, 2, 70, entries, RA_WATCH2_BLOCK_ENTRIES, 0);
    // Assert
    CHECK_EQ(sStats.rxWaitLines - lines, RX_WAIT_DEFAULT);
}

TEST(GivenAListWithThreeGroups_WhenThePcReadsEveryPacket_ThenOneWindowSendsEachGroupOnce)
{
    // Arrange
    sim_ram(0x02100000)[0] = 0xA0;
    sim_ram(0x02100010)[0] = 0xA1;
    sim_ram(0x02100020)[0] = 0xA2;
    const uint32_t entries[] = { 0x02100000, 1, 0x02100010, 1 | RA_WATCH_FLAG_GROUP, 0x02100020, 1 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendLongList(12, entries, 3);
    host_takeIn();
    gSim.hostTakesIn = 1;
    int packets = sim_transfersOn(EP_IN);
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_transfersOn(EP_IN), packets + 3);
    for (int group = 0; group < 3; group++)
    {
        SimTransfer* packet = inTransferBack(2 - group);
        CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], group);
        CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUPS], 3);
        CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 1);
        CHECK_EQ(packet->data[RA_FRAME_OFS_PAYLOAD], 0xA0 + group);
    }
    CHECK_EQ(sStats.groupPackets, 2);
}

TEST(GivenAPcThatReadsTwoPacketsPerWindow_WhenTwoWindowsRun_ThenTheGroupsAfterGroup0TakeTurns)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 1, 0x02100010, 1 | RA_WATCH_FLAG_GROUP, 0x02100020, 1 | RA_WATCH_FLAG_GROUP,
                                 0x02100030, 1 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendLongList(12, entries, 4);
    host_takeIn();
    gSim.hostTakesIn = 1;
    gSim.hostTakesInLimit = 2;
    stubFrame(); // groups 0, 1 and 2, which nobody reads in this window
    host_takeIn();
    gSim.hostTakesIn = 1;
    gSim.hostTakesInLimit = 2;
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(inTransferBack(2)->data[RA_FRAME3_OFS_GROUP], 0);
    CHECK_EQ(inTransferBack(1)->data[RA_FRAME3_OFS_GROUP], 3);
    CHECK_EQ(inTransferBack(0)->data[RA_FRAME3_OFS_GROUP], 1);
}

TEST(GivenTwoGroups_WhenAWindowRuns_ThenGroup1GoesOutOfTheSecondBufferStartedWithoutAnotherE9)
{
    // Arrange
    sim_ram(0x02100010)[0] = 0xA1;
    const uint32_t entries[] = { 0x02100000, 1, 0x02100010, 1 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendLongList(12, entries, 2);
    host_takeIn();
    gSim.hostTakesIn = 1;
    int commands = gSim.logCount;
    // Act
    stubFrame();
    // Assert
    SimTransfer* packet = inTransferBack(0);
    CHECK_EQ(packet->buffer, 1);
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], 1);
    CHECK_EQ(packet->data[RA_FRAME_OFS_PAYLOAD], 0xA1);
    CHECK_EQ(inTransferBack(1)->buffer, 0);
    CHECK_EQ(sim_countEpSince(commands, 0xE9, EP_IN), 2);
    CHECK_EQ(sim_countEpSince(commands, 0xE8, EP_IN), 1);
}

TEST(GivenAPcThatDoesntReadGroup0_WhenTheWindowGivesUp_ThenGroup1WasWrittenAheadButNotSent)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 1, 0x02100010, 1 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendLongList(12, entries, 2);
    host_takeIn();
    int packets = sim_transfersOn(EP_IN);
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_transfersOn(EP_IN), packets + 1);
    CHECK_EQ(((const uint8_t*)gSim.buffers1[EP_IN])[RA_FRAME3_OFS_GROUP], 1);
    CHECK_EQ(sStats.groupPackets, 0);
}

TEST(GivenAGroupWrittenAheadButNotSent_WhenTheNextWindowRuns_ThenItGoesOutNextWithTheFollowingSequenceNumber)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 1, 0x02100010, 1 | RA_WATCH_FLAG_GROUP, 0x02100020, 1 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendLongList(12, entries, 3);
    host_takeIn();
    stubFrame(); // group 0 goes out, nobody reads it; group 1 is written ahead and dropped
    uint32_t sentSeq = host_get32(sim_lastTransfer(EP_IN)->data + RA_FRAME_OFS_SEQ);
    host_takeIn();
    gSim.hostTakesIn = 1;
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(inTransferBack(2)->data[RA_FRAME3_OFS_GROUP], 0);
    CHECK_EQ(host_get32(inTransferBack(2)->data + RA_FRAME_OFS_SEQ), sentSeq + 1);
    CHECK_EQ(inTransferBack(1)->data[RA_FRAME3_OFS_GROUP], 1);
    CHECK_EQ(host_get32(inTransferBack(1)->data + RA_FRAME_OFS_SEQ), sentSeq + 2);
    CHECK_EQ(inTransferBack(0)->data[RA_FRAME3_OFS_GROUP], 2);
}

TEST(GivenThePortClosesWhileGroup0IsSent_WhenTheWindowWaits_ThenGroup1IsNotSent)
{
    // Arrange: the window's first event reads stop at their limit (24), so the setup closing the port is read
    // while the window waits for group 0
    const uint32_t entries[] = { 0x02100000, 1, 0x02100010, 1 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendLongList(12, entries, 2);
    host_takeIn();
    for (uint32_t i = 0; i < rausb_params.maxEventsPerFrame; i++)
        sim_event(SIM_EVENT_SOF);
    sim_setup(0x21, 0x22, 0, 0, 0);
    gSim.hostTakesIn = 1;
    int packets = sim_transfersOn(EP_IN);
    // Act
    stubFrame();
    // Assert
    CHECK(!sDtr);
    CHECK_EQ(sim_transfersOn(EP_IN), packets + 1);
    CHECK_EQ(inTransferBack(0)->data[RA_FRAME3_OFS_GROUP], 0);
}

TEST(GivenAWindowLinesTuneOf0_WhenAWindowRuns_ThenOnlyGroup0GoesOut)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 1, 0x02100010, 1 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendTune(TUNE_WINDOW_LINES, 0);
    sendLongList(12, entries, 2);
    host_takeIn();
    gSim.hostTakesIn = 1;
    int packets = sim_transfersOn(EP_IN);
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_transfersOn(EP_IN), packets + 1);
    CHECK_EQ(sStats.windowStops, 1);
}

TEST(GivenTheGameHadSlot1_WhenTheNextWindowRuns_ThenEveryGroupGoesOut)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 1, 0x02100010, 1 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendLongList(12, entries, 2);
    rausb_frame(1);
    host_takeIn();
    gSim.hostTakesIn = 1;
    int packets = sim_transfersOn(EP_IN);
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_transfersOn(EP_IN), packets + 2);
}

TEST(GivenTheCardLockWasBusy_WhenTheNextWindowRuns_ThenEveryGroupGoesOut)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 1, 0x02100010, 1 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendLongList(12, entries, 2);
    rausb_frame(2);
    host_takeIn();
    gSim.hostTakesIn = 1;
    int packets = sim_transfersOn(EP_IN);
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_transfersOn(EP_IN), packets + 2);
}

TEST(GivenMoreGroupsThanTheWindowHasTimeFor_WhenAWindowRuns_ThenItStopsSendingAndSaysSo)
{
    // Arrange
    uint32_t entries[2 * 40];
    for (int i = 0; i < 40; i++)
    {
        entries[2 * i] = 0x02100000 + i;
        entries[2 * i + 1] = 1 | RA_WATCH_FLAG_GROUP;
    }
    connectStub();
    sendLongList(12, entries, 40);
    host_takeIn();
    gSim.hostTakesIn = 1;
    int packets = sim_transfersOn(EP_IN);
    // Act
    stubFrame();
    // Assert
    CHECK(sim_transfersOn(EP_IN) - packets < 41);
    CHECK_EQ(sStats.windowStops, 1);
}

TEST(GivenAShortPacketWrittenAhead_WhenTheWindowIsLateByThen_ThenItStillGoesOut)
{
    // Arrange: a 2-line window is over once group 0 went out (every scanline read is one line later here)
    const uint32_t entries[] = { 0x02100000, 4, 0x02200000, 96 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendTune(TUNE_WINDOW_LINES, 2);
    sendLongList(12, entries, 2);
    host_takeIn();
    gSim.hostTakesIn = 1;
    int packets = sim_transfersOn(EP_IN);
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_transfersOn(EP_IN), packets + 2);
    CHECK_EQ(inTransferBack(0)->data[RA_FRAME3_OFS_GROUP], 1);
    CHECK_EQ(sStats.windowStops, 0);
}

TEST(GivenALongPacketWrittenAhead_WhenTheWindowIsLateByThen_ThenItIsDropped)
{
    // Arrange: as above, but group 1's packet (32 + 97 bytes) is one the window would wait for
    const uint32_t entries[] = { 0x02100000, 4, 0x02200000, 97 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendTune(TUNE_WINDOW_LINES, 2);
    sendLongList(12, entries, 2);
    host_takeIn();
    gSim.hostTakesIn = 1;
    int packets = sim_transfersOn(EP_IN);
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_transfersOn(EP_IN), packets + 1);
    CHECK_EQ(inTransferBack(0)->data[RA_FRAME3_OFS_GROUP], 0);
    CHECK_EQ(sStats.windowStops, 1);
}

TEST(GivenALongPacketDroppedAsLate_WhenTheNextWindowIsLateAgain_ThenItGoesOutAnyway)
{
    // Arrange: group 1 is always late in a 2-line window; the first window drops it
    const uint32_t entries[] = { 0x02100000, 4, 0x02200000, 97 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendTune(TUNE_WINDOW_LINES, 2);
    sendLongList(12, entries, 2);
    host_takeIn();
    gSim.hostTakesIn = 1;
    stubFrame();
    int packets = sim_transfersOn(EP_IN);
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_transfersOn(EP_IN), packets + 2);
    CHECK_EQ(inTransferBack(0)->data[RA_FRAME3_OFS_GROUP], 1);
    CHECK_EQ(sStats.lateSends, 1);
}

TEST(GivenGroupsThatAreAlwaysLate_WhenWindowsRun_ThenEveryGroupStillComesRound)
{
    // Arrange: four long groups after group 0, each too late for a 2-line window
    const uint32_t entries[] = { 0x02100000, 4, 0x02200000, 200 | RA_WATCH_FLAG_GROUP, 0x02300000, 200 | RA_WATCH_FLAG_GROUP,
                                 0x02240000, 200 | RA_WATCH_FLAG_GROUP, 0x02340000, 200 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendTune(TUNE_WINDOW_LINES, 2);
    sendLongList(12, entries, 5);
    host_takeIn();
    gSim.hostTakesIn = 1;
    int first = sim_transfersOn(EP_IN);
    // Act
    runFrames(8);
    // Assert: every second window sends the group the window before dropped
    int seen[5] = { 0 };
    for (int back = 0; back < sim_transfersOn(EP_IN) - first; back++)
        seen[inTransferBack(back)->data[RA_FRAME3_OFS_GROUP] & RA_FRAME3_GROUP_MASK]++;
    for (int g = 1; g < 5; g++)
        CHECK_EQ(seen[g], 1);
    CHECK_EQ(sStats.lateSends, 4);
}

TEST(GivenALateSendBefore_WhenTheNextGroupIsLate_ThenItIsDroppedAgain)
{
    // Arrange: group 1 went out late in the second window
    const uint32_t entries[] = { 0x02100000, 4, 0x02200000, 200 | RA_WATCH_FLAG_GROUP, 0x02300000, 200 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendTune(TUNE_WINDOW_LINES, 2);
    sendLongList(12, entries, 3);
    host_takeIn();
    gSim.hostTakesIn = 1;
    runFrames(2);
    int packets = sim_transfersOn(EP_IN);
    // Act
    stubFrame();
    // Assert: only group 0; group 2 waits for the window after (late sends don't chain)
    CHECK_EQ(sim_transfersOn(EP_IN), packets + 1);
    CHECK_EQ(inTransferBack(0)->data[RA_FRAME3_OFS_GROUP], 0);
    CHECK_EQ(sStats.lateSends, 1);
}

TEST(GivenAnEmptyGroup0_WhenAWindowRuns_ThenGroup0GoesOutWithoutPayload)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 4 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendLongList(12, entries, 1);
    host_takeIn();
    gSim.hostTakesIn = 1;
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(inTransferBack(1)->data[RA_FRAME3_OFS_GROUP], 0);
    CHECK_EQ(host_get16(inTransferBack(1)->data + RA_FRAME_OFS_PAYLOAD_LEN), 0);
    CHECK_EQ(inTransferBack(0)->data[RA_FRAME3_OFS_GROUP], 1);
    CHECK_EQ(host_get16(inTransferBack(0)->data + RA_FRAME_OFS_PAYLOAD_LEN), 4);
}

TEST(GivenAPointerSetInGroup0_WhenGroup1ReadsRelativeToIt_ThenItGetsZerosBecauseEveryGroupStartsWithoutABase)
{
    // Arrange
    host_put32(sim_ram(0x02200000), 0x02300000);
    host_put32(sim_ram(0x02300010), 0xDEADBEEF);
    const uint32_t entries[] = { 0x02200000, 4 | RA_WATCH_FLAG_SET_BASE,
                                 0x10, 4 | RA_WATCH_FLAG_RELATIVE | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendLongList(12, entries, 2);
    host_takeIn();
    gSim.hostTakesIn = 1;
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(host_get32(inTransferBack(0)->data + RA_FRAME_OFS_PAYLOAD), 0);
}

TEST(GivenAGroupLongerThanThePayload_WhenItGoesOut_ThenItIsCutAt480BytesAndTheNextGroupIsWhole)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 300, 0x02200000, 300, 0x02300000, 100 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendLongList(12, entries, 3);
    host_takeIn();
    gSim.hostTakesIn = 1;
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(host_get16(inTransferBack(1)->data + RA_FRAME_OFS_PAYLOAD_LEN), RA_FRAME_PAYLOAD_MAX);
    CHECK_EQ(host_get16(inTransferBack(0)->data + RA_FRAME_OFS_PAYLOAD_LEN), 100);
}

TEST(GivenGroupFlagsInARaw1List_WhenTheNextPacketGoesOut_ThenItIsOneRaf2PacketWithEveryEntry)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 1, 0x02100010, 1 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendWatchList(3, entries, 2);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_MAGIC), RA_FRAME2_MAGIC);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 2);
}

TEST(GivenALongListInUse_WhenARaw1ListArrives_ThenPacketsAreRaf2Again)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 1, 0x02100010, 1 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendLongList(12, entries, 2);
    sendWatchList(13, entries, 1);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_MAGIC), RA_FRAME2_MAGIC);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_LIST_VERSION), 13);
}

// ============================================================================================ tune blocks

TEST(GivenALatencyTuneBelow0x40_WhenItArrives_ThenTheLatencyStays)
{
    // Arrange: 0x020 hung the cart in the hardware sweep
    connectStub();
    sendTune(TUNE_LATENCY, 0x20);
    // Act
    nextFramePacket();
    // Assert
    CHECK_EQ(sim_lastCommand(0xEB)->settings & 0x1FFF, 0x60);
}

TEST(GivenALatencyTuneOf0x40_WhenTheNextWindowRuns_ThenTheCardCommandsUseIt)
{
    // Arrange
    connectStub();
    sendTune(TUNE_LATENCY, 0x40);
    // Act
    nextFramePacket();
    // Assert
    CHECK_EQ(sim_lastCommand(0xEB)->settings & 0x1FFF, 0x40);
    CHECK_EQ(sStats.tunes, 1);
}

TEST(GivenATxWaitTuneAbove32_WhenItArrives_ThenItIsIgnored)
{
    // Arrange
    connectStub();
    // Act
    sendTune(TUNE_TX_WAIT, 33);
    // Assert
    CHECK_EQ(sStats.txWaitLimit, TX_WAIT_DEFAULT);
    CHECK_EQ(sStats.tunes, 0);
}

TEST(GivenAnUnknownTuneKey_WhenItArrives_ThenNothingChanges)
{
    // Arrange
    connectStub();
    // Act
    sendTune(99, 1);
    // Assert
    CHECK_EQ(sStats.tunes, 0);
}

TEST(GivenTimingOnAndTimer3Running_WhenAWindowRuns_ThenTimer2IsBorrowedAndLeftAsItWas)
{
    // Arrange
    gSimTimerH[3] = TM_ENABLE;
    gSimTimerH[2] = 0x0040; // stopped, IRQ bit set by the game
    connectStub();
    sendTune(TUNE_TIMING, 1);
    // Act
    nextFramePacket();
    // Assert
    CHECK_EQ(sStats.timer, 2);
    CHECK_EQ(gSimTimerH[2], 0x0040);
    CHECK_EQ(gSimTimerH[3], TM_ENABLE);
}

TEST(GivenTimingOnAndTimer3CountingTimer2sOverflows_WhenAWindowRuns_ThenTimer1IsBorrowed)
{
    // Arrange
    gSimTimerH[3] = TM_ENABLE | TM_CASCADE;
    connectStub();
    sendTune(TUNE_TIMING, 1);
    // Act
    nextFramePacket();
    // Assert
    CHECK_EQ(sStats.timer, 1);
    CHECK_EQ(gSimTimerH[1], 0);
}

TEST(GivenTimingOnAndAllTimersRunning_WhenAWindowRuns_ThenNoTimerIsBorrowed)
{
    // Arrange
    for (int n = 0; n < 4; n++)
        gSimTimerH[n] = TM_ENABLE;
    connectStub();
    sendTune(TUNE_TIMING, 1);
    // Act
    nextFramePacket();
    // Assert
    CHECK_EQ(sStats.timer, 0xFF);
    for (int n = 0; n < 4; n++)
        CHECK_EQ(gSimTimerH[n], TM_ENABLE);
}

// ============================================================================================ delta packets

TEST(GivenADeltaListWithABigGroup_WhenItGoesOutTheFirstTime_ThenThePacketIsFull)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 200 };
    connectStub();
    sendDeltaList(12, entries, 1);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_LIST_VERSION), 12);
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], 0);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 200);
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD, sim_ram(0x02100000), 200);
}

TEST(GivenABigGroupSentOnce_WhenTwoWordsChange_ThenTheNextPacketCarriesOnlyTheirChunks)
{
    // Arrange: words 1 and 16, in chunks 0 (words 0-7) and 2 (words 16-23)
    const uint32_t entries[] = { 0x02100000, 200 };
    connectStub();
    sendDeltaList(12, entries, 1);
    nextFramePacket();
    host_put32(sim_ram(0x02100004), 0x11223344);
    sim_ram(0x02100042)[0] = 0x5A;
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    const uint8_t* delta = packet->data + RA_FRAME_OFS_PAYLOAD;
    static const uint8_t mask[RA_DELTA_MASK_SIZE] = { 0xFF, 0x00, 0xFF };
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], RA_FRAME3_GROUP_DELTA);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), RA_DELTA_MASK_SIZE + 64);
    CHECK_MEM(delta, mask, RA_DELTA_MASK_SIZE);
    CHECK_MEM(delta + RA_DELTA_MASK_SIZE, sim_ram(0x02100000), 32);
    CHECK_MEM(delta + RA_DELTA_MASK_SIZE + 32, sim_ram(0x02100040), 32);
    CHECK_EQ(sStats.deltaPackets, 1);
    CHECK_EQ(sStats.deltaWords, 16);
}

TEST(GivenABigGroupSentOnce_WhenNothingChanges_ThenTheNextPacketIsJustAnEmptyMask)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 200 };
    connectStub();
    sendDeltaList(12, entries, 1);
    nextFramePacket();
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    static const uint8_t mask[RA_DELTA_MASK_SIZE] = { 0 };
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], RA_FRAME3_GROUP_DELTA);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), RA_DELTA_MASK_SIZE);
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD, mask, RA_DELTA_MASK_SIZE);
}

TEST(GivenAListWithoutTheDeltaFlag_WhenABigGroupGoesOutAgain_ThenItIsFull)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 200 };
    connectStub();
    sendLongList(12, entries, 1);
    nextFramePacket();
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], 0);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 200);
    CHECK_EQ(sStats.deltaGroups, 0);
}

TEST(GivenAGroupOf96Bytes_WhenItGoesOutAgain_ThenItIsFullBecauseItGoesWithoutWaitingAnyway)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, RA_DELTA_MIN_PAYLOAD };
    connectStub();
    sendDeltaList(12, entries, 1);
    nextFramePacket();
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], 0);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), RA_DELTA_MIN_PAYLOAD);
}

TEST(GivenAKeyframeTune_WhenTheNextPacketGoesOut_ThenItIsFull)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 200 };
    connectStub();
    sendDeltaList(12, entries, 1);
    nextFramePacket();
    sendTune(RA_TUNE_KEY_KEYFRAME, 1);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], 0);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 200);
}

TEST(GivenDeltaPacketsGoingOut_WhenThePortIsOpenedAgain_ThenTheFirstPacketIsFull)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 200 };
    connectStub();
    sendDeltaList(12, entries, 1);
    nextFramePacket();
    nextFramePacket();
    host_takeIn();
    host_closePort(stubFrame);
    // Act
    host_openPort(stubFrame);
    // Assert
    SimTransfer* packet = sim_lastTransfer(EP_IN);
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], 0);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 200);
}

TEST(GivenAGroupSentOnceInFull_WhenItsNext64PacketsGoOut_ThenTheLastOfThemIsFullAgain)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 200 };
    connectStub();
    sendDeltaList(12, entries, 1);
    nextFramePacket();
    int deltas = 0;
    SimTransfer* packet = NULL;
    // Act
    for (int i = 0; i < RAUSB_DELTA_FULL_EVERY; i++)
    {
        packet = nextFramePacket();
        deltas += (packet->data[RA_FRAME3_OFS_GROUP] & RA_FRAME3_GROUP_DELTA) != 0;
    }
    // Assert
    CHECK_EQ(deltas, RAUSB_DELTA_FULL_EVERY - 1);
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], 0);
}

TEST(GivenEveryWordChanged_WhenTheNextPacketGoesOut_ThenItIsFullBecauseADeltaWouldBeLonger)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 200 };
    connectStub();
    sendDeltaList(12, entries, 1);
    nextFramePacket();
    for (int i = 0; i < 200; i++)
        sim_ram(0x02100000)[i] ^= 0xFF;
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], 0);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 200);
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD, sim_ram(0x02100000), 200);
}

TEST(GivenAnOddPayloadLength_WhenItsLastByteChanges_ThenTheDeltaCarriesTheLastWordZeroPadded)
{
    // Arrange
    memset(sim_ram(0x02100000), 0x77, 0x100);
    const uint32_t entries[] = { 0x02100000, 101 };
    connectStub();
    sendDeltaList(12, entries, 1);
    nextFramePacket();
    sim_ram(0x02100064)[0] = 0x12;
    memset(sBlock, 0xEE, sizeof(sBlock)); // whatever the bytes behind the payload are, the last word is padded with 0
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    const uint8_t* delta = packet->data + RA_FRAME_OFS_PAYLOAD;
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], RA_FRAME3_GROUP_DELTA);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), RA_DELTA_MASK_SIZE + 8);
    CHECK_EQ(delta[3], 0x03); // words 24 and 25, the last chunk
    CHECK_EQ(host_get32(delta + RA_DELTA_MASK_SIZE), 0x77777777);
    CHECK_EQ(host_get32(delta + RA_DELTA_MASK_SIZE + 4), 0x12);
}

TEST(GivenDeltaCheckOn_WhenADeltaGoesOut_ThenTheWholePayloadFollowsTheChangedWords)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 200 };
    connectStub();
    sendTune(RA_TUNE_KEY_DELTA_CHECK, 1);
    sendDeltaList(12, entries, 1);
    nextFramePacket();
    host_put32(sim_ram(0x02100010), 0xCAFEF00D);
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    const uint8_t* delta = packet->data + RA_FRAME_OFS_PAYLOAD;
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], RA_FRAME3_GROUP_DELTA);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), RA_DELTA_MASK_SIZE + 32 + 200);
    CHECK_MEM(delta + RA_DELTA_MASK_SIZE, sim_ram(0x02100000), 32); // the first chunk
    CHECK_MEM(delta + RA_DELTA_MASK_SIZE + 32, sim_ram(0x02100000), 200);
}

TEST(GivenAGroupWrittenAheadAndDropped_WhenItGoesOutNext_ThenItIsFull)
{
    // Arrange: every group goes out once; then a window whose group 0 nobody reads drops group 1, written ahead
    const uint32_t entries[] = { 0x02100000, 4, 0x02200000, 200 | RA_WATCH_FLAG_GROUP,
                                 0x02300000, 200 | RA_WATCH_FLAG_GROUP };
    connectStub();
    sendDeltaList(12, entries, 3);
    host_takeIn();
    gSim.hostTakesIn = 1;
    stubFrame();
    gSim.hostTakesIn = 0;
    stubFrame();
    host_takeIn();
    gSim.hostTakesIn = 1;
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(inTransferBack(1)->data[RA_FRAME3_OFS_GROUP], 1);
    CHECK_EQ(host_get16(inTransferBack(1)->data + RA_FRAME_OFS_PAYLOAD_LEN), 200);
    CHECK_EQ(inTransferBack(0)->data[RA_FRAME3_OFS_GROUP], 2 | RA_FRAME3_GROUP_DELTA);
}

TEST(GivenGroupsNeedingMoreThanTheHashStore_WhenTheListIsAdopted_ThenOnlyTheFirstOnesGetHashes)
{
    // Arrange: 20 groups of 480 bytes, 15 chunks each
    uint32_t entries[2 * 20];
    for (int i = 0; i < 20; i++)
    {
        entries[2 * i] = 0x02100000 + 0x200 * i;
        entries[2 * i + 1] = RA_FRAME_PAYLOAD_MAX | (i > 0 ? RA_WATCH_FLAG_GROUP : 0);
    }
    connectStub();
    // Act
    sendDeltaList(12, entries, 20);
    // Assert
    const uint32_t fit = RAUSB_HASH_BYTES / 4 / 15;
    CHECK(fit >= 16 && fit < 20);
    CHECK_EQ(sStats.deltaGroups, fit);
    CHECK_EQ(sHashAt[fit - 1], (fit - 1) * 15 + 1);
    CHECK_EQ(sHashAt[fit], 0);
}

TEST(GivenTwoWordsOfAChunkFlippingTheSameBit_WhenTheNextPacketGoesOut_ThenTheChunkIsInIt)
{
    // Arrange: without the rotation between words the hash misses this (bit 31 of both words flips)
    const uint32_t entries[] = { 0x02100000, 200 };
    connectStub();
    sendDeltaList(12, entries, 1);
    nextFramePacket();
    sim_ram(0x02100023)[0] ^= 0x80;
    sim_ram(0x02100027)[0] ^= 0x80;
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    static const uint8_t mask[RA_DELTA_MASK_SIZE] = { 0x00, 0xFF };
    CHECK_EQ(packet->data[RA_FRAME3_OFS_GROUP], RA_FRAME3_GROUP_DELTA);
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD, mask, RA_DELTA_MASK_SIZE);
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD + RA_DELTA_MASK_SIZE, sim_ram(0x02100020), 32);
}

TEST(GivenAGroupWhoseLastChunkIsShort_WhenItsLastWordChanges_ThenTheDeltaCarriesJustThatChunk)
{
    // Arrange: 200 bytes = 50 words, chunks of 8 and a last one of 2 (words 48 and 49)
    const uint32_t entries[] = { 0x02100000, 200 };
    connectStub();
    sendDeltaList(12, entries, 1);
    nextFramePacket();
    sim_ram(0x021000C4)[0]++;
    // Act
    SimTransfer* packet = nextFramePacket();
    // Assert
    static const uint8_t mask[RA_DELTA_MASK_SIZE] = { 0, 0, 0, 0, 0, 0, 0x03 };
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), RA_DELTA_MASK_SIZE + 8);
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD, mask, RA_DELTA_MASK_SIZE);
    CHECK_MEM(packet->data + RA_FRAME_OFS_PAYLOAD + RA_DELTA_MASK_SIZE, sim_ram(0x021000C0), 8);
}

TEST(GivenOneWordChangingAtATime_WhenEachPacketGoesOut_ThenItAlwaysCarriesThatWordsChunk)
{
    // Arrange: a 480-byte group; each frame one random word gets a new random value
    const uint32_t entries[] = { 0x02100000, RA_FRAME_PAYLOAD_MAX };
    connectStub();
    sendDeltaList(12, entries, 1);
    nextFramePacket();
    uint32_t seed = 777;
    for (int frame = 0; frame < 200; frame++)
    {
        seed = seed * 1103515245u + 12345u;
        uint32_t word = (seed >> 8) % 120;
        uint32_t old = host_get32(sim_ram(0x02100000 + 4 * word));
        host_put32(sim_ram(0x02100000 + 4 * word), old ^ (seed | 1));
        // Act
        SimTransfer* packet = nextFramePacket();
        // Assert (a full packet every 64th carries it too)
        if (packet->data[RA_FRAME3_OFS_GROUP] & RA_FRAME3_GROUP_DELTA)
        {
            const uint8_t* mask = packet->data + RA_FRAME_OFS_PAYLOAD;
            CHECK((mask[word / 8] >> (word % 8)) & 1);
            CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), RA_DELTA_MASK_SIZE + 32);
        }
    }
}

TEST(GivenRamChangingEveryFrame_WhenThePcAppliesEveryPacket_ThenItAlwaysHasTheGroupAsTheStubRead)
{
    // Arrange: a few scattered bytes change per frame, sometimes many (full packets), over 300 frames
    const uint32_t entries[] = { 0x02100001, 3, 0x02100100, 4, 0x02100203, 250 };
    uint8_t expected[257], decoded[257];
    connectStub();
    sendDeltaList(12, entries, 3);
    uint32_t seed = 12345;
    int deltas = 0;
    // Act
    for (int frame = 0; frame < 300; frame++)
    {
        int changes = frame % 37 == 0 ? 200 : frame % 5;
        for (int c = 0; c < changes; c++)
        {
            seed = seed * 1103515245u + 12345u;
            uint32_t at = (seed >> 8) % 257;
            uint32_t address = at < 3 ? 0x02100001 + at : at < 7 ? 0x02100100 + at - 3 : 0x02100203 + at - 7;
            sim_ram(address)[0] = (uint8_t)(seed >> 24);
        }
        memcpy(expected, sim_ram(0x02100001), 3);
        memcpy(expected + 3, sim_ram(0x02100100), 4);
        memcpy(expected + 7, sim_ram(0x02100203), 250);
        deltas += applyGroupPacket(decoded, sizeof(decoded), nextFramePacket());
        // Assert
        CHECK_MEM(decoded, expected, sizeof(expected));
    }
    CHECK(deltas > 200);
}

// ============================================================================================ backlog

TEST(GivenABacklogList_WhenSlot1IsMappedToTheArm9_ThenGroup0IsRecordedWithoutACardCommand)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 8 };
    connectStub();
    adoptBacklogList(entries, 1);
    host_put32(sim_ram(0x02100000), 0x11223344);
    int commands = gSim.logCount;
    // Act
    rausb_frame(1);
    // Assert
    CHECK_EQ(gSim.logCount, commands);
    CHECK_EQ(sBacklogEnd - sBacklogStart, 2 + 2);
    CHECK_EQ(sBacklog[sBacklogStart], sVblanks);
    CHECK_EQ(sBacklog[sBacklogStart + 1], 8 | (RA_BACKLOG_REC_FULL << 16));
    CHECK_EQ(sBacklog[sBacklogStart + 2], 0x11223344);
}

TEST(GivenTheCardLockIsTaken_WhenTheVBlankRuns_ThenGroup0IsRecorded)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 8 };
    connectStub();
    adoptBacklogList(entries, 1);
    // Act
    rausb_frame(2);
    // Assert
    CHECK_EQ(sBacklogEnd - sBacklogStart, 2 + 2);
}

TEST(GivenThreeVBlanksWithoutTheBus_WhenTheNextWindowRuns_ThenARaf4PacketCarriesThemInOrderBeforeTheRaf3Packet)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 8 };
    connectStub();
    adoptBacklogList(entries, 1);
    uint32_t first = sVblanks + 1;
    for (int status = 1; status <= 3; status++)
    {
        sim_ram(0x02100000)[0] = (uint8_t)status;
        rausb_frame((uint32_t)status);
    }
    sim_ram(0x02100000)[0] = 4;
    int packets = sim_transfersOn(EP_IN);
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_transfersOn(EP_IN), packets + 2);
    SimTransfer* backlog = inTransferBack(1);
    SimTransfer* live = inTransferBack(0);
    BacklogRecord records[8];
    CHECK_EQ(backlogRecords(backlog, records, 8), 3);
    for (int i = 0; i < 3; i++)
    {
        CHECK_EQ(records[i].vblank, first + (uint32_t)i);
        CHECK(records[i].full);
        CHECK_EQ(records[i].dataLength, 8);
        CHECK_EQ(records[i].data[0], i + 1);
    }
    CHECK_EQ(host_get16(backlog->data + RA_FRAME_OFS_LIST_VERSION), 12);
    CHECK_EQ(host_get32(live->data), RA_FRAME3_MAGIC);
    CHECK_EQ(host_get32(live->data + RA_FRAME_OFS_FRAME), first + 3);
    CHECK_EQ(live->data[RA_FRAME_OFS_PAYLOAD], 4);
    CHECK_EQ(host_get32(live->data + RA_FRAME_OFS_SEQ), host_get32(backlog->data + RA_FRAME_OFS_SEQ) + 1);
    CHECK_EQ(sBacklogEnd, sBacklogStart);
}

TEST(GivenOneByteChangingBetweenRecordedVBlanks_WhenTheBacklogGoesOut_ThenTheSecondRecordCarriesOnlyItsChunk)
{
    // Arrange: 96 bytes = 3 chunks; byte 0x40 is in chunk 2 (words 16-23)
    const uint32_t entries[] = { 0x02100000, 96 };
    connectStub();
    adoptBacklogList(entries, 1);
    rausb_frame(1);
    sim_ram(0x02100040)[0] = 0x5A;
    rausb_frame(1);
    // Act
    stubFrame();
    // Assert
    BacklogRecord records[8];
    CHECK_EQ(backlogRecords(inTransferBack(1), records, 8), 2);
    static const uint8_t mask[RA_DELTA_MASK_SIZE] = { 0x00, 0x00, 0xFF };
    CHECK(!records[1].full);
    CHECK_EQ(records[1].dataLength, RA_DELTA_MASK_SIZE + 32);
    CHECK_MEM(records[1].data, mask, RA_DELTA_MASK_SIZE);
    CHECK_MEM(records[1].data + RA_DELTA_MASK_SIZE, sim_ram(0x02100040), 32);
}

TEST(GivenNothingChangingBetweenRecordedVBlanks_WhenTheBacklogGoesOut_ThenTheSecondRecordIsAnEmptyMask)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 96 };
    connectStub();
    adoptBacklogList(entries, 1);
    rausb_frame(1);
    rausb_frame(1);
    // Act
    stubFrame();
    // Assert
    BacklogRecord records[8];
    static const uint8_t mask[RA_DELTA_MASK_SIZE] = { 0 };
    CHECK_EQ(backlogRecords(inTransferBack(1), records, 8), 2);
    CHECK_EQ(records[1].dataLength, RA_DELTA_MASK_SIZE);
    CHECK_MEM(records[1].data, mask, RA_DELTA_MASK_SIZE);
}

TEST(GivenRecordsSentBefore_WhenTheNextVBlankIsRecorded_ThenItIsADeltaAgainstTheLastOne)
{
    // Arrange: the PC keeps the last record it got, so the chain goes on across windows
    const uint32_t entries[] = { 0x02100000, 96 };
    connectStub();
    adoptBacklogList(entries, 1);
    rausb_frame(1);
    stubFrame();
    // Act
    rausb_frame(1);
    // Assert
    CHECK_EQ(sBacklog[sBacklogStart + 1], RA_DELTA_MASK_SIZE);
}

TEST(GivenAKeyframeTune_WhenTheNextVBlankIsRecorded_ThenItsRecordIsFull)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 96 };
    connectStub();
    adoptBacklogList(entries, 1);
    rausb_frame(1);
    stubFrame();
    sendTune(RA_TUNE_KEY_KEYFRAME, 1);
    // Act
    rausb_frame(1);
    // Assert
    CHECK_EQ(sBacklog[sBacklogStart + 1], 96 | (RA_BACKLOG_REC_FULL << 16));
}

TEST(GivenAListWithoutTheBacklogFlag_WhenSlot1IsMappedToTheArm9_ThenNothingIsRecorded)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 8 };
    connectStub();
    sendDeltaList(12, entries, 1);
    // Act
    rausb_frame(1);
    // Assert
    CHECK_EQ(sBacklogEnd, sBacklogStart);
    CHECK_EQ(sStats.backlogRecords, 0);
}

TEST(GivenThePortIsClosed_WhenSlot1IsMappedToTheArm9_ThenNothingIsRecorded)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 8 };
    connectStub();
    adoptBacklogList(entries, 1);
    gSim.hostTakesIn = 0;
    host_closePort(stubFrame);
    // Act
    rausb_frame(1);
    // Assert
    CHECK_EQ(sBacklogEnd, sBacklogStart);
}

TEST(GivenAGroup0Over472Bytes_WhenSlot1IsMappedToTheArm9_ThenNothingIsRecorded)
{
    // Arrange: a full record of it wouldn't fit a packet
    const uint32_t entries[] = { 0x02100000, RA_BACKLOG_GROUP0_MAX + 1 };
    connectStub();
    adoptBacklogList(entries, 1);
    // Act
    rausb_frame(1);
    // Assert
    CHECK_EQ(sBacklogEnd, sBacklogStart);
}

TEST(GivenAGroup0Of472Bytes_WhenAFullRecordOfItGoesOut_ThenItFillsOnePacket)
{
    // Arrange: every word changed, so the record is full
    const uint32_t entries[] = { 0x02100000, RA_BACKLOG_GROUP0_MAX };
    connectStub();
    adoptBacklogList(entries, 1);
    memset(sim_ram(0x02100000), 0x3C, RA_BACKLOG_GROUP0_MAX);
    rausb_frame(1);
    // Act
    stubFrame();
    // Assert
    SimTransfer* backlog = inTransferBack(1);
    CHECK_EQ(host_get16(backlog->data + RA_FRAME_OFS_PAYLOAD_LEN), RA_FRAME_PAYLOAD_MAX);
    CHECK_EQ(backlog->data[RA_FRAME4_OFS_RECORDS], 1);
}

TEST(GivenGroup0ChangingInEveryVBlank_WhenMoreVBlanksAreSkippedThanTheQueueHolds_ThenTheRestAreCountedAsDropped)
{
    // Arrange: a full record of 96 bytes is 26 words, and one being built needs 30: 14 fit in 384 words
    const uint32_t entries[] = { 0x02100000, 96 };
    connectStub();
    adoptBacklogList(entries, 1);
    uint32_t recorded = sStats.backlogRecords;
    // Act
    for (int i = 0; i < 25; i++)
    {
        memset(sim_ram(0x02100000), i + 1, 96);
        rausb_frame(1);
    }
    // Assert
    CHECK_EQ(RAUSB_BACKLOG_WORDS, 384);
    CHECK_EQ(sStats.backlogRecords - recorded, 14);
    CHECK_EQ(sBacklogDropped, 11);
}

TEST(GivenDroppedVBlanks_WhenTheBacklogGoesOut_ThenItsPacketsSayHowMany)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 96 };
    connectStub();
    adoptBacklogList(entries, 1);
    for (int i = 0; i < 25; i++)
    {
        memset(sim_ram(0x02100000), i + 1, 96);
        rausb_frame(1);
    }
    int from = gSim.transferCount;
    // Act
    stubFrame();
    // Assert
    const SimTransfer* backlog = inTransferSince(from);
    CHECK_EQ(host_get32(backlog->data), RA_FRAME4_MAGIC);
    CHECK_EQ(host_get16(backlog->data + RA_FRAME4_OFS_DROPPED), 11);
}

TEST(GivenAVBlankDroppedFromAFullQueue_WhenTheNextVBlankIsRecorded_ThenItsRecordIsFull)
{
    // Arrange: a window limit of 0 lines sends one backlog packet per window, so the window queues its own VBlank;
    // making room for it moves what is left of the queue to the front
    const uint32_t entries[] = { 0x02100000, 96 };
    connectStub();
    adoptBacklogList(entries, 1);
    sendTune(TUNE_WINDOW_LINES, 0);
    for (int i = 0; i < 20; i++)
    {
        memset(sim_ram(0x02100000), i + 1, 96);
        rausb_frame(1);
    }
    memset(sim_ram(0x02100000), 0x77, 96);
    // Act
    stubFrame();
    // Assert
    const uint32_t* record = lastQueuedRecord();
    CHECK_EQ(record[0], sVblanks);
    CHECK_EQ(record[1], 96 | (RA_BACKLOG_REC_FULL << 16));
    CHECK_EQ(record[2], 0x77777777);
    CHECK_EQ(sBacklogStart, 0);
}

TEST(GivenABacklogThePcDoesntTake_WhenTheWindowGivesUp_ThenNoRaf3PacketGoesOutAndThisVBlankIsQueued)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 8 };
    connectStub();
    adoptBacklogList(entries, 1);
    rausb_frame(1);
    gSim.hostTakesIn = 0;
    int packets = sim_transfersOn(EP_IN);
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_transfersOn(EP_IN), packets + 1);
    CHECK_EQ(host_get32(sim_lastTransfer(EP_IN)->data), RA_FRAME4_MAGIC);
    CHECK_EQ(sBacklogEnd - sBacklogStart, 2 + 2);
    CHECK_EQ(sBacklog[sBacklogStart], sVblanks);
}

TEST(GivenAPacketThePcHasntTaken_WhenTheNextWindowRuns_ThenItsVBlankIsRecorded)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 8 };
    connectStub();
    adoptBacklogList(entries, 1);
    gSim.hostTakesIn = 0;
    stubFrame();
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sBacklogEnd - sBacklogStart, 2 + 2);
    CHECK_EQ(sBacklog[sBacklogStart], sVblanks);
}

TEST(GivenRecordedVBlanks_WhenAListWithoutTheBacklogFlagIsAdopted_ThenTheyAreGone)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 8 };
    connectStub();
    adoptBacklogList(entries, 1);
    gSim.hostTakesIn = 0;
    rausb_frame(1);
    rausb_frame(1);
    // Act
    sendDeltaList(13, entries, 1);
    // Assert
    CHECK_EQ(sBacklogEnd, sBacklogStart);
}

TEST(GivenTwoGroups_WhenTheBacklogGoesOut_ThenItCarriesGroup0AndTheWindowStillSendsEveryGroup)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 4, 0x02100010, 4 | RA_WATCH_FLAG_GROUP };
    connectStub();
    adoptBacklogList(entries, 2);
    host_put32(sim_ram(0x02100000), 0xAABBCCDD);
    rausb_frame(1);
    int packets = sim_transfersOn(EP_IN);
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_transfersOn(EP_IN), packets + 3);
    BacklogRecord records[8];
    CHECK_EQ(backlogRecords(inTransferBack(2), records, 8), 1);
    CHECK_EQ(records[0].dataLength, 4);
    CHECK_EQ(host_get32(records[0].data), 0xAABBCCDD);
    CHECK_EQ(inTransferBack(2)->data[RA_FRAME3_OFS_GROUPS], 2);
}

TEST(GivenTimingOn_WhenASkippedVBlankIsRecorded_ThenItIsTimedAndTheTimerIsLeftAsItWas)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 8 };
    gSimTimerH[3] = 0x0040; // stopped, IRQ bit set by the game
    connectStub();
    adoptBacklogList(entries, 1);
    sendTune(TUNE_TIMING, 1);
    // Act
    rausb_frame(1);
    // Assert
    CHECK_EQ(sStats.recordsTimed, 1);
    CHECK_EQ(gSimTimerH[3], 0x0040);
}

TEST(GivenTimingOff_WhenASkippedVBlankIsRecorded_ThenNoTimerIsTouched)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 8 };
    gSimTimerH[3] = 0x0040;
    connectStub();
    adoptBacklogList(entries, 1);
    // Act
    rausb_frame(1);
    // Assert
    CHECK_EQ(sStats.recordsTimed, 0);
    CHECK_EQ(sBacklogEnd - sBacklogStart, 2 + 2);
    CHECK_EQ(gSimTimerH[3], 0x0040);
}

TEST(GivenTimingOnAndARecordedVBlank_WhenTheWindowSendsIt_ThenTheWindowCountsAsABacklogWindow)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 8 };
    connectStub();
    adoptBacklogList(entries, 1);
    sendTune(TUNE_TIMING, 1);
    rausb_frame(1);
    uint32_t windows = sStats.windows;
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sStats.backlogWins, 1);
    CHECK_EQ(sStats.windows, windows + 1);
    CHECK_EQ(sBacklogSent, 0);
}

TEST(GivenRamChangingEveryVBlankAndRunsOfSkippedVBlanks_WhenThePcAppliesEveryPacket_ThenItHasGroup0OfEveryVBlank)
{
    // Arrange: runs of up to 20 VBlanks without the bus between windows, a few scattered bytes changing each VBlank
    const uint32_t entries[] = { 0x02100001, 3, 0x02100100, 4, 0x02100203, 93 };
    static uint8_t expected[700][100];
    uint8_t live[100], record[100];
    connectStub();
    adoptBacklogList(entries, 3);
    // what the PC got last, as a base for the deltas: the RAM hasn't changed since the list went in
    memcpy(live, sim_ram(0x02100001), 3);
    memcpy(live + 3, sim_ram(0x02100100), 4);
    memcpy(live + 7, sim_ram(0x02100203), 93);
    memcpy(record, live, sizeof(record));
    uint32_t firstVblank = sVblanks + 1;
    int fromTransfer = gSim.transferCount;
    uint32_t seed = 4321;
    int skipLeft = 0;
    // Act
    for (int frame = 0; frame < 600; frame++)
    {
        for (int c = 0; c < frame % 4; c++)
        {
            seed = seed * 1103515245u + 12345u;
            uint32_t at = (seed >> 8) % 100;
            uint32_t address = at < 3 ? 0x02100001 + at : at < 7 ? 0x02100100 + at - 3 : 0x02100203 + at - 7;
            sim_ram(address)[0] = (uint8_t)(seed >> 24);
        }
        uint32_t vblank = sVblanks + 1;
        memcpy(expected[vblank - firstVblank], sim_ram(0x02100001), 3);
        memcpy(expected[vblank - firstVblank] + 3, sim_ram(0x02100100), 4);
        memcpy(expected[vblank - firstVblank] + 7, sim_ram(0x02100203), 93);
        if (skipLeft == 0 && frame % 23 == 5 && frame < 580) // the last frames empty the queue
            skipLeft = 1 + frame % 20;
        if (skipLeft > 0)
        {
            skipLeft--;
            rausb_frame(1 + (uint32_t)(frame % 3));
        }
        else
            stubFrame();
    }
    // Assert: every VBlank arrives once, in order, as group 0 was in it
    uint32_t next = firstVblank;
    for (int i = fromTransfer; i < gSim.transferCount; i++)
    {
        const SimTransfer* t = &gSim.transfers[i % SIM_TRANSFERS_MAX];
        if (t->ep != EP_IN)
            continue;
        if (host_get32(t->data) == RA_FRAME4_MAGIC)
        {
            BacklogRecord records[64];
            int n = backlogRecords(t, records, 64);
            for (int r = 0; r < n; r++)
            {
                applyDelta(record, sizeof(record), records[r].data, records[r].dataLength, records[r].full);
                CHECK_EQ(records[r].vblank, next);
                CHECK_MEM(record, expected[next - firstVblank], sizeof(record));
                next++;
            }
        }
        else
        {
            applyGroupPacket(live, sizeof(live), t);
            CHECK_EQ(host_get32(t->data + RA_FRAME_OFS_FRAME), next);
            CHECK_MEM(live, expected[next - firstVblank], sizeof(live));
            next++;
        }
    }
    CHECK_EQ(next, sVblanks + 1);
    CHECK_EQ(sBacklogDropped, 0);
    CHECK(sStats.backlogRecords > 100);
}

// ============================================================================================ waiting for long packets

TEST(GivenALongPacketThePcReadsAtOnce_WhenAWindowRuns_ThenTheWindowWaitsUntilItIsSent)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 200 };
    connectStub();
    sendWatchList(1, entries, 1);
    host_takeIn();
    gSim.hostTakesIn = 1;
    uint32_t waits = sStats.txWaits, done = sStats.txWaitDone;
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sStats.txWaits, waits + 1);
    CHECK_EQ(sStats.txWaitDone, done + 1);
    CHECK(!sTxBusy);
}

TEST(GivenALongPacketNobodyReads_WhenAWindowRuns_ThenTheWindowGivesUpAfterTheWaitLimit)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 200 };
    connectStub();
    sendWatchList(1, entries, 1);
    host_takeIn();
    uint32_t done = sStats.txWaitDone, lines = sStats.txWaitLines;
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sStats.txWaitDone, done);
    CHECK_EQ(sStats.txWaitLines - lines, TX_WAIT_DEFAULT);
    CHECK(sTxBusy);
}

TEST(GivenAShortPacket_WhenAWindowRuns_ThenTheWindowDoesntWait)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 4 };
    connectStub();
    sendWatchList(1, entries, 1);
    uint32_t waits = sStats.txWaits;
    // Act
    nextFramePacket();
    // Assert
    CHECK_EQ(sStats.txWaits, waits);
}

TEST(GivenTxWaitTunedOff_WhenALongPacketGoesOut_ThenTheWindowDoesntWait)
{
    // Arrange
    const uint32_t entries[] = { 0x02100000, 200 };
    connectStub();
    sendTune(TUNE_TX_WAIT, 0);
    sendWatchList(1, entries, 1);
    uint32_t waits = sStats.txWaits;
    // Act
    nextFramePacket();
    // Assert
    CHECK_EQ(sStats.txWaits, waits);
}

// ============================================================================================ event loop

TEST(GivenMoreEventsThanTheLimit_WhenAWindowRuns_ThenTheRestStayQueued)
{
    // Arrange
    startStub();
    for (int i = 0; i < 30; i++)
        sim_event(SIM_EVENT_SOF);
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(gSim.queueCount, 30 - 24);
}

TEST(GivenNoEventsBeforeThePortIsOpen_WhenAWindowRuns_ThenTwoEmptyReadsEndIt)
{
    // Arrange
    startStub();
    int commands = gSim.logCount;
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_countSince(commands, 0xEB, -1), 2);
}

TEST(GivenAnOpenPortAndOnlyTheSentPacketsEvent_WhenAWindowRuns_ThenOneReadEndsIt)
{
    // Arrange
    connectStub();
    host_takeIn();
    int commands = gSim.logCount;
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_countSince(commands, 0xEB, -1), 1);
}

TEST(GivenLastStopTunedOff_WhenAWindowRuns_ThenItReadsUntilTheQueueStaysEmpty)
{
    // Arrange
    connectStub();
    sendTune(TUNE_LAST_STOP, 0);
    host_takeIn();
    int commands = gSim.logCount;
    // Act
    stubFrame();
    // Assert
    CHECK_EQ(sim_countSince(commands, 0xEB, -1), 1 + 2);
}

// ============================================================================================ helpers

// One VBlank with the bus free; every window must end with the controller interrupt off, the cartridge IRQ
// acknowledged and the card mode as the game left it.
static void stubFrame(void)
{
    gSimIf = 0;
    gSimAuxSpiCntHi = 0xC0;
    rausb_frame(0);
    if (gSim.hung)
        FAIL("the cart firmware hung: %s", gSim.fault);
    if (gSim.irqEnabled)
        FAIL("the window ended with the controller interrupt on (no E8 12)");
    if (gSimIf != IRQ_CARD_LINE)
        FAIL("the window didn't acknowledge the cartridge IRQ");
    if (gSimAuxSpiCntHi != 0xC0)
        FAIL("the window didn't restore the card mode");
}

static void runFrames(int count)
{
    for (int i = 0; i < count; i++)
        stubFrame();
}

// The first VBlank of a game started without a hand-over: USB init.
static void startStub(void)
{
    stubFrame();
    if (!sStarted)
        FAIL("USB didn't start");
}

// Started, enumerated, the port open; the first frame packet is waiting on 0x82.
static void connectStub(void)
{
    startStub();
    host_enumerate(stubFrame);
    host_openPort(stubFrame);
    if (!gSim.active[EP_IN])
        FAIL("no frame packet after the port opened");
}

// What the Connect App leaves behind for the game: a running device and the hand-over in the loader's params.
static void leaveDeviceRunning(uint32_t handoffFlags)
{
    static const uint8_t coding115200[7] = { 0x00, 0xC2, 0x01, 0x00, 0, 0, 8 };
    sim_setInits(1);
    gSim.connected = 1;
    gSim.address = HOST_DEVICE_ADDRESS;
    if (handoffFlags & RA_HANDOFF_FLAG_CONFIGURED)
    {
        gSim.open[EP_NOTIFY] = gSim.open[EP_OUT] = gSim.open[EP_IN] = 1;
        if (handoffFlags & RA_HANDOFF_FLAG_RX_ARMED)
            sim_startTransfer(EP_OUT, RA_BLOCK_SIZE, NULL);
        if (handoffFlags & RA_HANDOFF_FLAG_TX_BUSY)
            sim_startTransfer(EP_IN, 68, NULL);
    }
    rausb_params.handoff = RAUSB_HANDOFF_VALID | handoffFlags;
    memcpy(rausb_params.lineCoding, coding115200, 7);
}

// The PC reads the waiting frame packet; the next window sends a new one, which is returned.
static SimTransfer* nextFramePacket(void)
{
    int packets = sim_transfersOn(EP_IN);
    host_takeIn();
    stubFrame();
    if (sim_transfersOn(EP_IN) != packets + 1)
        FAIL("no new frame packet");
    return sim_lastTransfer(EP_IN);
}

// A short watch block: entries are (address, size word) pairs.
static void sendWatchList(uint16_t version, const uint32_t* entries, uint32_t count)
{
    uint8_t block[RA_BLOCK_SIZE];
    host_put32(block + RA_WATCH_OFS_MAGIC, RA_WATCH_MAGIC);
    host_put16(block + RA_WATCH_OFS_VERSION, version);
    host_put16(block + RA_WATCH_OFS_COUNT, (uint16_t)count);
    for (uint32_t i = 0; i < count; i++)
    {
        host_put32(block + RA_WATCH_OFS_ENTRIES + i * RA_WATCH_ENTRY_SIZE, entries[2 * i]);
        host_put32(block + RA_WATCH_OFS_ENTRIES + i * RA_WATCH_ENTRY_SIZE + 4, entries[2 * i + 1]);
    }
    host_sendBulk(stubFrame, block, RA_WATCH_OFS_ENTRIES + count * RA_WATCH_ENTRY_SIZE);
}

// A RAW2 list: every block (RA_WATCH2_BLOCK_ENTRIES entries but the last), one bulk transfer and frame each.
static void sendLongListWithFlags(uint16_t version, const uint32_t* entries, uint32_t count, uint32_t flags)
{
    uint32_t blocks = count == 0 ? 1 : (count + RA_WATCH2_BLOCK_ENTRIES - 1) / RA_WATCH2_BLOCK_ENTRIES;
    for (uint32_t b = 0; b < blocks; b++)
    {
        uint32_t first = b * RA_WATCH2_BLOCK_ENTRIES;
        uint32_t inBlock = count - first < RA_WATCH2_BLOCK_ENTRIES ? count - first : RA_WATCH2_BLOCK_ENTRIES;
        sendListBlock(version, b, blocks, count, entries + 2 * first, inBlock, flags);
    }
}

// A RAW2 list from a PC that doesn't decode delta packets.
static void sendLongList(uint16_t version, const uint32_t* entries, uint32_t count)
{
    sendLongListWithFlags(version, entries, count, 0);
}

// A RAW2 list that asks for delta packets.
static void sendDeltaList(uint16_t version, const uint32_t* entries, uint32_t count)
{
    sendLongListWithFlags(version, entries, count, RA_WATCH2_FLAG_DELTA);
}

// A RAW2 list (version 12) that asks for delta packets and the backlog, adopted with nothing queued; from then on the
// PC reads every packet as soon as it starts.
static void adoptBacklogList(const uint32_t* entries, uint32_t count)
{
    sendLongListWithFlags(12, entries, count, RA_WATCH2_FLAG_DELTA | RA_WATCH2_FLAG_BACKLOG);
    host_takeIn();
    gSim.hostTakesIn = 1;
    runFrames(3);
    if (sListVersion != 12 || sBacklogStart != sBacklogEnd)
        FAIL("the backlog list wasn't adopted with an empty queue");
}

// The records of a RAF4 packet, in order. Fails the test on a packet whose records don't add up.
static int backlogRecords(const SimTransfer* packet, BacklogRecord* out, int max)
{
    if (host_get32(packet->data) != RA_FRAME4_MAGIC)
        FAIL("not a RAF4 packet");
    const uint8_t* payload = packet->data + RA_FRAME_OFS_PAYLOAD;
    uint32_t length = host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN);
    int count = 0;
    for (uint32_t at = 0; at < length; count++)
    {
        if (count >= max || at + RA_BACKLOG_REC_HEADER_SIZE > length)
            FAIL("a record header past the payload, or more than %d records", max);
        BacklogRecord* r = &out[count];
        r->vblank = host_get32(payload + at + RA_BACKLOG_REC_OFS_VBLANK);
        r->dataLength = host_get16(payload + at + RA_BACKLOG_REC_OFS_LENGTH);
        r->full = (payload[at + RA_BACKLOG_REC_OFS_FLAGS] & RA_BACKLOG_REC_FULL) != 0;
        r->data = payload + at + RA_BACKLOG_REC_HEADER_SIZE;
        if (r->dataLength & 3)
            FAIL("a record of %u data bytes", r->dataLength);
        at += RA_BACKLOG_REC_HEADER_SIZE + r->dataLength;
        if (at > length)
            FAIL("a record past the payload");
    }
    if (count != packet->data[RA_FRAME4_OFS_RECORDS])
        FAIL("%d records, the header says %u", count, packet->data[RA_FRAME4_OFS_RECORDS]);
    return count;
}

// The newest record in the stub's queue (the test fails if it is empty).
static const uint32_t* lastQueuedRecord(void)
{
    if (sBacklogStart == sBacklogEnd)
        FAIL("the queue is empty");
    const uint32_t* last = 0;
    for (uint32_t at = sBacklogStart; at < sBacklogEnd; at += 2 + ((sBacklog[at + 1] & 0xFFFF) >> 2))
        last = sBacklog + at;
    return last;
}

// Block `index` of a RAW2 list of `total` entries, holding `count` entries.
static void sendListBlock(uint16_t version, uint32_t index, uint32_t blocks, uint32_t total, const uint32_t* entries,
    uint32_t count, uint32_t flags)
{
    uint8_t block[RA_BLOCK_SIZE];
    memset(block, 0, sizeof(block));
    host_put32(block + RA_WATCH2_OFS_MAGIC, RA_WATCH2_MAGIC);
    host_put16(block + RA_WATCH2_OFS_VERSION, version);
    host_put16(block + RA_WATCH2_OFS_COUNT, (uint16_t)count);
    host_put32(block + RA_WATCH2_OFS_FLAGS, flags);
    block[RA_WATCH2_OFS_BLOCK] = (uint8_t)index;
    block[RA_WATCH2_OFS_BLOCKS] = (uint8_t)blocks;
    host_put16(block + RA_WATCH2_OFS_TOTAL, (uint16_t)total);
    for (uint32_t i = 0; i < count; i++)
    {
        host_put32(block + RA_WATCH2_OFS_ENTRIES + i * RA_WATCH_ENTRY_SIZE, entries[2 * i]);
        host_put32(block + RA_WATCH2_OFS_ENTRIES + i * RA_WATCH_ENTRY_SIZE + 4, entries[2 * i + 1]);
    }
    host_sendBulk(stubFrame, block, RA_WATCH2_OFS_ENTRIES + count * RA_WATCH_ENTRY_SIZE);
}

// What the PC does with a RAF3 packet of a group whose payload is `length` bytes: a full packet replaces `payload`, a
// delta packet changes the words its mask names. Returns 1 for a delta packet. Fails the test on a malformed delta.
static int applyGroupPacket(uint8_t* payload, uint32_t length, const SimTransfer* packet)
{
    const uint8_t* data = packet->data + RA_FRAME_OFS_PAYLOAD;
    uint32_t wire = host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN);
    int full = !(packet->data[RA_FRAME3_OFS_GROUP] & RA_FRAME3_GROUP_DELTA);
    if (full && wire != length)
        FAIL("a full packet of %u bytes for a group of %u", wire, length);
    applyDelta(payload, length, data, wire, full);
    return !full;
}

// The same for a payload of `wire` bytes at `data` that is full (zero-padded to a whole word for a backlog record) or a
// delta (mask, then the words it names).
static void applyDelta(uint8_t* payload, uint32_t length, const uint8_t* data, uint32_t wire, int full)
{
    if (full)
    {
        if (wire < length || wire > ((length + 3) & ~3u))
            FAIL("a full payload of %u bytes for a group of %u", wire, length);
        memcpy(payload, data, length);
        return;
    }
    uint32_t words = (length + 3) / 4, changed = 0;
    for (uint32_t i = 0; i < words; i++)
    {
        if (!(data[i / 8] & (1u << (i % 8))))
            continue;
        uint32_t at = RA_DELTA_MASK_SIZE + 4 * changed++;
        if (at + 4 > wire)
            FAIL("the mask names more words than the delta carries");
        for (uint32_t b = 0; b < 4 && 4 * i + b < length; b++)
            payload[4 * i + b] = data[at + b];
    }
    if (RA_DELTA_MASK_SIZE + 4 * changed != wire && RA_DELTA_MASK_SIZE + 4 * changed + 4 * words != wire)
        FAIL("a delta of %u bytes for %u changed words", wire, changed);
}

// The first bulk IN transfer started at or after index `from` of the transfer log.
static SimTransfer* inTransferSince(int from)
{
    for (int i = from; i < gSim.transferCount; i++)
    {
        SimTransfer* t = &gSim.transfers[i % SIM_TRANSFERS_MAX];
        if (t->ep == EP_IN)
            return t;
    }
    FAIL("no IN transfer since %d", from);
    return NULL;
}

// The bulk IN transfer `back` places before the newest one (0 = the newest).
static SimTransfer* inTransferBack(int back)
{
    int oldest = gSim.transferCount > SIM_TRANSFERS_MAX ? gSim.transferCount - SIM_TRANSFERS_MAX : 0;
    for (int i = gSim.transferCount - 1; i >= oldest; i--)
    {
        SimTransfer* t = &gSim.transfers[i % SIM_TRANSFERS_MAX];
        if (t->ep == EP_IN && back-- == 0)
            return t;
    }
    FAIL("fewer IN transfers than asked for");
    return NULL;
}

static void sendTune(uint32_t key, uint32_t value)
{
    uint8_t block[12];
    host_put32(block, RAUSB_TUNE_MAGIC);
    host_put32(block + 4, key);
    host_put32(block + 8, value);
    host_sendBulk(stubFrame, block, sizeof(block));
}

static void checkUtf16(const uint8_t* descriptor, int length, const char* expected)
{
    int characters = (int)strlen(expected);
    CHECK_EQ(length, 2 + 2 * characters);
    CHECK_EQ(descriptor[0], length);
    CHECK_EQ(descriptor[1], 3);
    for (int i = 0; i < characters; i++)
    {
        CHECK_EQ(descriptor[2 + 2 * i], (uint8_t)expected[i]);
        CHECK_EQ(descriptor[3 + 2 * i], 0);
    }
}
