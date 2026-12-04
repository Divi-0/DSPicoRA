// Unit tests of the Connect App (dspicora-app main.c): its screens, the companion's hello, the hand-over record and
// the USB start rules, run frame by frame against the simulated cart and PC with the app's real USB device
// (dsusb.c). main.c is included, so the tests see its state; leaving the app and booting Pico Launcher jump back
// into the test, the RA loader install is faked.
#include <setjmp.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "unit.h"
#include "simcart.h"
#include "simhost.h"
#include "fake_ui.h"

static void fakeExit(int code) __attribute__((noreturn));

#define main connectAppMain
#define exit(code) fakeExit(code)
#define install_files fakeInstallFiles
#define install_checkLauncher fakeCheckLauncher
#define install_fileName fakeInstallFileName
#include "main.c"
#undef main
#undef exit
#undef install_files
#undef install_checkLauncher
#undef install_fileName

#define EP_OUT 0x02
#define EP_IN  0x82
#define TEST_USER "TestUser"

static jmp_buf sAppReturn;
static int sAppExited, sAppBooted;
static InstallResult sInstallResult = INSTALL_OK;
static InstallResult sLauncherResult = INSTALL_OK;
static u32 sFilesWritten;
static const char* sFailedPath = "";

static void startApp(void);
static int runAppFrames(int count);
static void oneAppFrame(void);
static void connectApp(void);
static void sendHello(int loggedIn, const char* user);
static void sendWatchList(const uint32_t* entries, uint32_t count);
static void leaveHandOverRecord(uint32_t flags);
static int handOverRecordIsValid(void);

// ============================================================================================ errors

TEST(GivenNoCartAnswers_WhenTheAppStarts_ThenItShowsNoDspicoAndLeavesUsbAlone)
{
    // Arrange
    gSim.cardId = 0xFFFFFFFF;
    // Act
    startApp();
    // Assert
    CHECK_STR(gUi.heading, "No DSpico on the card bus");
    CHECK_CONTAINS(gUi.topText, "card ID FFFFFFFF");
    CHECK_EQ(sim_count(0xE8, -1), 0);
}

TEST(GivenAnErrorScreen_WhenBIsPressed_ThenTheAppExits)
{
    // Arrange
    gSim.cardId = 0;
    startApp();
    gFakeKeysNextFrame = KEY_B;
    // Act
    runAppFrames(1);
    // Assert
    CHECK(sAppExited);
}

TEST(GivenTheSdCardCantBeRead_WhenTheAppStarts_ThenItSaysSoAndLeavesUsbAlone)
{
    // Arrange
    sInstallResult = INSTALL_ERR_SD_READ;
    // Act
    startApp();
    // Assert
    CHECK_STR(gUi.heading, "Can't read the SD card");
    CHECK_EQ(sim_count(0xE8, 0x01), 0);
}

TEST(GivenAFileCantBeWritten_WhenTheAppStarts_ThenTheErrorNamesTheFile)
{
    // Arrange
    sInstallResult = INSTALL_ERR_SD_WRITE;
    sFailedPath = RA_LOADER_7_PATH;
    // Act
    startApp();
    // Assert
    CHECK_STR(gUi.heading, "Can't write to the SD card");
    CHECK_CONTAINS(gUi.topText, "Writing " RA_LOADER_7_PATH " failed.");
}

TEST(GivenNoPicoLauncher_WhenTheAppStarts_ThenItSaysSo)
{
    // Arrange
    sLauncherResult = INSTALL_ERR_NO_LAUNCHER;
    // Act
    startApp();
    // Assert
    CHECK_STR(gUi.heading, "Pico Launcher not found");
    CHECK_EQ(sim_count(0xE8, 0x01), 0);
}

TEST(GivenAnUnsupportedPicoLauncher_WhenTheAppStarts_ThenItSaysSo)
{
    // Arrange
    sLauncherResult = INSTALL_ERR_LAUNCHER;
    // Act
    startApp();
    // Assert
    CHECK_STR(gUi.heading, "Pico Launcher not supported");
}

TEST(GivenTheUsbStartsAreUsedUp_WhenTheAppStarts_ThenItSaysUsbCantStartAgain)
{
    // Arrange
    sim_setInits(RA_USB_INITS_LIMIT);
    // Act
    startApp();
    // Assert
    CHECK_STR(gUi.heading, "USB can't start again");
    CHECK_STR(gUi.bottomTitle, "To get achievements");
    CHECK_EQ(sim_count(0xE8, 0x01), 0);
}

// ============================================================================================ start

TEST(GivenFilesWereWritten_WhenTheAppStarts_ThenItShowsWhatWasInstalledFor90Frames)
{
    // Arrange
    sFilesWritten = 2;
    // Act
    appStart();
    // Assert
    CHECK_STR(gUi.heading, "RA loader installed");
    CHECK_CONTAINS(gUi.topText, "2 files written to " RA_LOADER_DIR);
    CHECK_EQ(gFakeVblanks, INSTALLED_FRAMES);
}

TEST(GivenAFreshCart_WhenTheAppStarts_ThenItStartsUsbAndAsksForTheCable)
{
    // Arrange: a cart that has just powered up
    // Act
    startApp();
    // Assert
    CHECK_STR(gUi.heading, "Plug in the USB cable");
    CHECK_CONTAINS(gUi.note, "USB start 1 of 3.");
    CHECK_EQ(sim_count(0xE8, 0x01), 1);
}

TEST(GivenTwoUsbStartsUsedBefore_WhenTheAppStarts_ThenTheNoteSaysItIsTheLastOne)
{
    // Arrange
    sim_setInits(2);
    // Act
    startApp();
    // Assert
    CHECK_CONTAINS(gUi.note, "Last USB start.");
}

TEST(GivenAFreshCart_WhenTheAppStarts_ThenAnOldHandOverRecordIsCleared)
{
    // Arrange: a record the app wrote, but not for a configured device
    leaveHandOverRecord(RA_HANDOFF_FLAG_DTR);
    // Act
    startApp();
    // Assert
    CHECK(!handOverRecordIsValid());
    CHECK_EQ(sim_count(0xE8, 0x01), 1);
}

TEST(GivenARecordWithABadChecksum_WhenTheAppStarts_ThenItStartsUsbFresh)
{
    // Arrange
    leaveHandOverRecord(RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR | RA_HANDOFF_FLAG_RX_ARMED);
    gSim.buffers[RA_HANDOFF_EP][RA_HANDOFF_OFS_SUM / 4]++;
    // Act
    startApp();
    // Assert
    CHECK_EQ(sim_count(0xE8, 0x01), 1);
    CHECK_STR(gUi.heading, "Plug in the USB cable");
}

// ============================================================================================ waiting for the PC

TEST(GivenUsbStarted_WhenThePcConfiguresTheDevice_ThenTheAppAsksToStartDspicoraOnThePc)
{
    // Arrange
    startApp();
    // Act
    host_enumerate(oneAppFrame);
    // Assert
    CHECK_STR(gUi.heading, "Start DSPicoRA on the PC");
}

TEST(GivenAConfiguredDevice_WhenThePortOpens_ThenTheAppWaitsForTheCompanion)
{
    // Arrange
    startApp();
    host_enumerate(oneAppFrame);
    // Act
    host_openPort(oneAppFrame);
    // Assert
    CHECK_STR(gUi.heading, "Waiting for the DSPicoRA app");
}

TEST(GivenAnOpenPort_WhenTheCompanionAsksForTheInfoBlock_ThenItIdentifiesTheConnectApp)
{
    // Arrange
    const uint32_t entries[] = { RA_INFO_VADDR, RA_INFO_SIZE };
    connectApp();
    sendWatchList(entries, 1);
    // Act
    oneAppFrame();
    // Assert
    const uint8_t* info = sim_lastTransfer(EP_IN)->data + RA_FRAME_OFS_PAYLOAD;
    CHECK_EQ(host_get32(info + RA_INFO_OFS_MAGIC), RA_INFO_MAGIC);
    CHECK_EQ(host_get16(info + RA_INFO_OFS_PROTOCOL), RA_STOCK_PROTOCOL_VERSION);
    CHECK_EQ(host_get16(info + RA_INFO_OFS_FEATURES), RA_INFO_FEATURE_CONNECT_APP | RA_INFO_FEATURE_SHORT_BLOCK);
    CHECK_EQ(host_get32(info + RA_INFO_OFS_GAMECODE), APP_GAMECODE);
    CHECK_EQ(host_get32(info + RA_INFO_OFS_STUB_VERSION), RA_STUB_VERSION);
}

TEST(GivenAPacketOf64Bytes_WhenItGoesOut_ThenFourBytesArePaddedSoItEndsShort)
{
    // Arrange: header + info block = 64 bytes, which Windows would hold back
    const uint32_t entries[] = { RA_INFO_VADDR, RA_INFO_SIZE };
    connectApp();
    sendWatchList(entries, 1);
    // Act
    oneAppFrame();
    // Assert
    SimTransfer* packet = sim_lastTransfer(EP_IN);
    CHECK_EQ(packet->length, RA_FRAME_HEADER_SIZE + RA_INFO_SIZE + 4);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), RA_INFO_SIZE + 4);
}

TEST(GivenAWatchEntryInMainRam_WhenThePacketGoesOut_ThenItsBytesAreZeros)
{
    // Arrange: the app has no game to read
    const uint32_t entries[] = { 0x02000000, 4 };
    connectApp();
    sendWatchList(entries, 1);
    // Act
    oneAppFrame();
    // Assert
    SimTransfer* packet = sim_lastTransfer(EP_IN);
    CHECK_EQ(host_get16(packet->data + RA_FRAME_OFS_PAYLOAD_LEN), 4);
    CHECK_EQ(host_get32(packet->data + RA_FRAME_OFS_PAYLOAD), 0);
}

TEST(GivenAnOpenPort_WhenTheCompanionSaysHelloLoggedIn_ThenTheAppShowsTheUserReadyForAchievements)
{
    // Arrange
    connectApp();
    // Act
    sendHello(1, TEST_USER);
    // Assert
    CHECK_STR(gUi.heading, "Ready for achievements");
    CHECK_CONTAINS(gUi.topText, TEST_USER);
}

TEST(GivenAnOpenPort_WhenTheCompanionSaysHello_ThenTheNextPacketEchoesItsVersion)
{
    // Arrange
    connectApp();
    sendHello(1, TEST_USER);
    // Act
    oneAppFrame();
    // Assert
    CHECK_EQ(host_get16(sim_lastTransfer(EP_IN)->data + RA_FRAME_OFS_LIST_VERSION), 0x55);
}

TEST(GivenAHelloWithAControlCharacterInTheName_WhenItArrives_ThenTheNameEndsBeforeIt)
{
    // Arrange
    connectApp();
    // Act
    sendHello(1, "Ab\x01" "cd");
    // Assert
    CHECK_STR(sUser, "Ab");
}

TEST(GivenTheCompanionIsNotLoggedIn_When700FramesPass_ThenTheAppKeepsAskingForALogin)
{
    // Arrange
    connectApp();
    sendHello(0, "");
    // Act
    int frames = runAppFrames(700);
    // Assert
    CHECK_EQ(frames, 700);
    CHECK(!sAppBooted);
    CHECK_STR(gUi.heading, "Log in on the PC");
}

TEST(GivenTheAppIsConnected_WhenThePcClosesThePort_ThenItWaitsForThePcAgain)
{
    // Arrange
    connectApp();
    sendHello(1, TEST_USER);
    // Act
    host_closePort(oneAppFrame);
    // Assert
    CHECK_STR(gUi.heading, "Start DSPicoRA on the PC");
}

// ============================================================================================ leaving

TEST(GivenTheAppIsWaiting_WhenBIsPressed_ThenItAsksBeforeReturningWithoutRaMode)
{
    // Arrange
    startApp();
    gFakeKeysNextFrame = KEY_B;
    // Act
    runAppFrames(1);
    // Assert
    CHECK_STR(gUi.dialog, "Return without RA mode?");
}

TEST(GivenTheReturnDialogIsOpen_WhenBIsPressed_ThenItCloses)
{
    // Arrange
    startApp();
    gFakeKeysNextFrame = KEY_B;
    runAppFrames(1);
    gFakeKeysNextFrame = KEY_B;
    // Act
    runAppFrames(1);
    // Assert
    CHECK_STR(gUi.dialog, "");
    CHECK(!sAppExited);
}

TEST(GivenTheReturnDialogIsOpen_WhenAIsPressed_ThenTheAppDisconnectsAndExitsWithoutARecord)
{
    // Arrange
    connectApp();
    gFakeKeysNextFrame = KEY_B;
    runAppFrames(1);
    gFakeKeysNextFrame = KEY_A;
    // Act
    runAppFrames(1);
    // Assert
    CHECK(sAppExited);
    CHECK(!sAppBooted);
    CHECK(!gSim.connected);
    CHECK(!handOverRecordIsValid());
}

TEST(GivenTheReturnDialogIsOpenWhileLoggedIn_When700FramesPass_ThenTheCountdownWaits)
{
    // Arrange
    connectApp();
    sendHello(1, TEST_USER);
    gFakeKeysNextFrame = KEY_B;
    runAppFrames(1);
    // Act
    runAppFrames(700);
    // Assert
    CHECK(!sAppBooted);
    CHECK_EQ(sCountdown, 0);
}

// ============================================================================================ hand-over

TEST(GivenTheCompanionIsLoggedIn_When10SecondsPass_ThenTheAppHandsOverAndStartsPicoLauncher)
{
    // Arrange
    connectApp();
    sendHello(1, TEST_USER);
    // Act
    runAppFrames(CONNECTED_FRAMES + 10);
    // Assert
    CHECK(sAppBooted);
    CHECK(handOverRecordIsValid());
}

TEST(GivenTheCompanionIsLoggedIn_WhenAIsPressed_ThenTheAppHandsOverAtOnce)
{
    // Arrange
    connectApp();
    sendHello(1, TEST_USER);
    gFakeKeysNextFrame = KEY_A;
    // Act
    int frames = runAppFrames(10);
    // Assert
    CHECK(sAppBooted);
    CHECK(frames <= 3);
}

TEST(GivenAnIdleLink_WhenTheAppHandsOver_ThenTheRecordDescribesTheRunningDevice)
{
    // Arrange
    static const uint8_t coding115200[7] = { 0x00, 0xC2, 0x01, 0x00, 0, 0, 8 };
    connectApp();
    sendHello(1, TEST_USER);
    gFakeKeysNextFrame = KEY_A;
    // Act
    runAppFrames(10);
    // Assert
    const uint8_t* record = (const uint8_t*)gSim.buffers[RA_HANDOFF_EP];
    CHECK_EQ(host_get16(record + RA_HANDOFF_OFS_VERSION), 1);
    CHECK_EQ(host_get16(record + RA_HANDOFF_OFS_FLAGS),
        RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR | RA_HANDOFF_FLAG_RX_ARMED);
    CHECK_MEM(record + RA_HANDOFF_OFS_LINE_CODING, coding115200, 7);
    CHECK_EQ(host_get32(record + RA_HANDOFF_OFS_SEQ), sSeq);
}

TEST(GivenAPacketThePcDoesntRead_WhenTheAppHandsOver_ThenItWaitsAtMost60FramesAndRecordsIt)
{
    // Arrange
    connectApp();
    sendHello(1, TEST_USER);
    gSim.hostTakesIn = 0;
    runAppFrames(2);
    gFakeKeysNextFrame = KEY_A;
    // Act
    int frames = runAppFrames(100);
    // Assert
    CHECK(sAppBooted);
    CHECK(frames >= HANDOFF_MAX_FRAMES);
    CHECK(frames <= HANDOFF_MAX_FRAMES + 2);
    CHECK(host_get16((const uint8_t*)gSim.buffers[RA_HANDOFF_EP] + RA_HANDOFF_OFS_FLAGS) & RA_HANDOFF_FLAG_TX_BUSY);
}

TEST(GivenARecordFromAnEarlierRun_WhenTheAppStarts_ThenItTakesTheDeviceOverWithoutUsbInit)
{
    // Arrange
    leaveHandOverRecord(RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR | RA_HANDOFF_FLAG_RX_ARMED);
    // Act
    startApp();
    // Assert
    CHECK_STR(gUi.heading, "Looking for the DSPicoRA app");
    CHECK_EQ(sim_count(0xE8, 0x01), 0);
    CHECK(!handOverRecordIsValid());
}

TEST(GivenATakenOverDevice_WhenTheCompanionSaysHello_ThenTheAppIsReadyWithoutUsbInit)
{
    // Arrange
    leaveHandOverRecord(RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR | RA_HANDOFF_FLAG_RX_ARMED);
    startApp();
    gSim.hostTakesIn = 1;
    // Act
    sendHello(1, TEST_USER);
    // Assert
    CHECK_STR(gUi.heading, "Ready for achievements");
    CHECK_EQ(sim_count(0xE8, 0x01), 0);
}

TEST(GivenATakenOverDeviceNobodyAnswers_When4SecondsPass_ThenUsbStartsFresh)
{
    // Arrange: a stale record (the DS restarted since)
    leaveHandOverRecord(RA_HANDOFF_FLAG_CONFIGURED | RA_HANDOFF_FLAG_DTR | RA_HANDOFF_FLAG_RX_ARMED);
    startApp();
    // Act
    runAppFrames(ADOPT_WAIT_FRAMES);
    // Assert
    CHECK_EQ(sim_count(0xE8, 0x01), 1);
    CHECK_STR(gUi.heading, "Plug in the USB cable");
}

// ============================================================================================ fakes and helpers

static void fakeExit(int code)
{
    sAppExited = 1;
    longjmp(sAppReturn, 1);
}

void boot_launcherInRaMode(void)
{
    sAppBooted = 1;
    longjmp(sAppReturn, 1);
}

const char* fakeInstallFileName(u32 index)
{
    static const char* const names[INSTALL_FILE_COUNT] =
    {
        "loader9.bin", "loader7.bin", "aplist.bin", "patchlist.bin", "savelist.bin",
    };
    return names[index];
}

InstallResult fakeInstallFiles(u32* written, char* path, u32 pathSize,
    void (*progress)(u32 index, InstallFileStatus status))
{
    *written = sFilesWritten;
    if (sInstallResult == INSTALL_ERR_SD_WRITE)
        snprintf(path, pathSize, "%s", sFailedPath);
    return sInstallResult;
}

InstallResult fakeCheckLauncher(void)
{
    return sLauncherResult;
}

// appStart and the first frame, which draws the screens.
static void startApp(void)
{
    if (setjmp(sAppReturn) == 0)
        appStart();
    runAppFrames(1);
}

// One frame; false if the app left during it (exit or Pico Launcher).
static int appFrameStays(void)
{
    if (setjmp(sAppReturn) != 0)
        return 0;
    appFrame();
    return 1;
}

// Runs frames until `count` ran or the app left; returns the frames run.
static int runAppFrames(int count)
{
    for (int i = 0; i < count; i++)
    {
        if (sAppExited || sAppBooted)
            return i;
        if (!appFrameStays())
            return i + 1;
    }
    return count;
}

static void oneAppFrame(void)
{
    runAppFrames(1);
}

// Started, enumerated, the port open, the PC reading every packet.
static void connectApp(void)
{
    gSim.hostTakesIn = 1;
    startApp();
    host_enumerate(oneAppFrame);
    host_openPort(oneAppFrame);
    if (sState != ST_WAIT_COMPANION)
        FAIL("the app isn't waiting for the companion (state %d)", sState);
}

static void sendHello(int loggedIn, const char* user)
{
    uint8_t hello[RA_HELLO_SIZE] = { 0 };
    host_put32(hello + RA_HELLO_OFS_MAGIC, RA_HELLO_MAGIC);
    host_put16(hello + RA_HELLO_OFS_VERSION, 0x55);
    host_put16(hello + RA_HELLO_OFS_FLAGS, loggedIn ? RA_HELLO_FLAG_LOGGED_IN : 0);
    strncpy((char*)hello + RA_HELLO_OFS_USER, user, 24);
    host_sendBulk(oneAppFrame, hello, sizeof(hello));
}

static void sendWatchList(const uint32_t* entries, uint32_t count)
{
    uint8_t block[RA_BLOCK_SIZE];
    host_put32(block + RA_WATCH_OFS_MAGIC, RA_WATCH_MAGIC);
    host_put16(block + RA_WATCH_OFS_VERSION, 1);
    host_put16(block + RA_WATCH_OFS_COUNT, (uint16_t)count);
    for (uint32_t i = 0; i < count; i++)
    {
        host_put32(block + RA_WATCH_OFS_ENTRIES + i * RA_WATCH_ENTRY_SIZE, entries[2 * i]);
        host_put32(block + RA_WATCH_OFS_ENTRIES + i * RA_WATCH_ENTRY_SIZE + 4, entries[2 * i + 1]);
    }
    host_sendBulk(oneAppFrame, block, RA_WATCH_OFS_ENTRIES + count * RA_WATCH_ENTRY_SIZE);
}

// What an earlier run of the app left when it started Pico Launcher: the record and the running device.
static void leaveHandOverRecord(uint32_t flags)
{
    static const uint8_t coding115200[7] = { 0x00, 0xC2, 0x01, 0x00, 0, 0, 8 };
    uint32_t* r = gSim.buffers[RA_HANDOFF_EP];
    memset(r, 0, 512);
    r[0] = RA_HANDOFF_MAGIC;
    r[1] = ~(uint32_t)RA_HANDOFF_MAGIC;
    r[2] = 1 | (flags << 16);
    memcpy((uint8_t*)r + RA_HANDOFF_OFS_LINE_CODING, coding115200, 7);
    uint32_t sum = 0;
    for (int i = 0; i < RA_HANDOFF_OFS_SUM / 4; i++)
        sum += r[i];
    r[RA_HANDOFF_OFS_SUM / 4] = sum;

    sim_setInits(1);
    gSim.connected = 1;
    if (flags & RA_HANDOFF_FLAG_CONFIGURED)
    {
        gSim.open[0x81] = gSim.open[EP_OUT] = gSim.open[EP_IN] = 1;
        if (flags & RA_HANDOFF_FLAG_RX_ARMED)
            sim_startTransfer(EP_OUT, 512, NULL);
    }
}

static int handOverRecordIsValid(void)
{
    const uint32_t* r = gSim.buffers[RA_HANDOFF_EP];
    uint32_t sum = 0;
    for (int i = 0; i < RA_HANDOFF_OFS_SUM / 4; i++)
        sum += r[i];
    return r[0] == RA_HANDOFF_MAGIC && r[1] == ~(uint32_t)RA_HANDOFF_MAGIC && (r[2] & 0xFFFF) == 1 &&
        r[RA_HANDOFF_OFS_SUM / 4] == sum;
}
