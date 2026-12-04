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
        RA_INFO_FEATURE_SHORT_BLOCK | RA_INFO_FEATURE_STATS | RA_INFO_FEATURE_TX_WAIT);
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
        RA_INFO_FEATURE_STATS | RA_INFO_FEATURE_TX_WAIT | RA_INFO_FEATURE_CHEATS_OFF);
}

TEST(GivenAnEntryRunningPastTheInfoBlock_WhenTheNextPacketGoesOut_ThenItsBytesAreZeros)
{
    // Arrange
    const uint32_t entries[] = { RA_INFO_VADDR + RA_INFO_SIZE - 2, 4 };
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

TEST(GivenATxWaitTuneAbove8_WhenItArrives_ThenItIsIgnored)
{
    // Arrange
    connectStub();
    // Act
    sendTune(TUNE_TX_WAIT, 9);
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
