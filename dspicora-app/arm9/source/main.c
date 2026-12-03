// DSPicoRA Connect App (dspicora.nds), stock DSpico firmware.
//
// Started from Pico Launcher like a game; the only file a user needs. It
// 1. installs the RA loader built into it into its own folder (RA_LOADER_DIR), never touching /_pico's files,
// 2. sets up the DS-driven USB device (CDC serial port, E8-EB) and waits for the companion app,
// 3. leaves a hand-over record in the firmware's buffer of an unused endpoint,
// 4. starts Pico Launcher through the RA loader (boot.c), which points that launcher's memory copy at the RA
//    loader. The next retail game started from it gets the achievements stub: the loader consumes the record,
//    and the stub takes over the running USB device instead of initializing it again.
// Protocol: protocol/PROTOCOL.md "Connect App and hand-over".
//
// The USB controller keeps running until the cart sees a card reset, which happens when the DS is switched on
// or restarted. A DS restart also loads the stock Pico Launcher and loader again: RA mode ends there.

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <nds.h>
#include "card.h"
#include "dsusb.h"
#include "ra_protocol.h"
#include "install.h"
#include "boot.h"
#include "ui.h"

#define APP_GAMECODE        0x41525344u // "DSRA", in frame headers and the info block
#define ADOPT_WAIT_FRAMES   240         // 4 s for the companion to answer a taken-over device
#define CONNECTED_FRAMES    600         // 10 s "connected" (counting only while logged in) before Pico Launcher
#define HANDOFF_MAX_FRAMES  60          // waiting for USB to go quiet before the hand-over
#define INSTALLED_FRAMES    90          // the "RA loader installed" screen after a first start
#define PLUG_CYCLE          120         // the plug's animation: up 1 s, half-way 1/6 s, in the rest

enum
{
    ST_ADOPTED,         // took over a device from an earlier run, waiting for the companion to say hello
    ST_WAIT_PC,         // USB started, waiting for the PC to configure the device and open the port
    ST_WAIT_COMPANION,  // port open, waiting for the companion's hello
    ST_CONNECTED,       // hello received; counting down once someone is logged in
    ST_HANDOFF,         // letting USB go quiet, then writing the record
    ST_LIMIT,           // no USB init left until the cart loses power (RA_USB_INITS_LIMIT)
    ST_ERROR,
};

enum
{
    ERR_NO_DSPICO,
    ERR_SD_READ,
    ERR_SD_WRITE,
    ERR_NO_LAUNCHER,
    ERR_LAUNCHER,
    ERR_HANDOFF,
};

static int sState;
static u32 sStateFrames;
static u32 sFrame;
static int sErrorKind;
static char sError[64];  // the error's detail: a card ID or a path
static u32 sInitsUsed;   // USB inits since the cart powered up, ours included
static bool sDialog;     // "Return without RA mode?" is open
static u32 sCountdown;   // frames counted towards CONNECTED_FRAMES

// what the companion asked for
static u16 sListVersion;
static u32 sWatch[2 * 16]; // address, size of up to 16 entries
static u32 sWatchCount;
static bool sHello;
static bool sLoggedIn;
static char sUser[25];

static u32 sSeq;
static u8 sInfo[RA_INFO_SIZE];
static u32 sPacket[128] ALIGN(4);

static void setState(int state)
{
    sState = state;
    sStateFrames = 0;
    sCountdown = 0;
    if (state == ST_HANDOFF || state == ST_LIMIT || state == ST_ERROR)
        sDialog = false; // nothing left to confirm
}

static void setError(int kind)
{
    sErrorKind = kind;
    setState(ST_ERROR);
}

static u32 get32(const u8* p) { return p[0] | (p[1] << 8) | (p[2] << 16) | ((u32)p[3] << 24); }
static u16 get16(const u8* p) { return (u16)(p[0] | (p[1] << 8)); }
static void put32(u8* p, u32 v) { p[0] = (u8)v; p[1] = (u8)(v >> 8); p[2] = (u8)(v >> 16); p[3] = (u8)(v >> 24); }
static void put16(u8* p, u32 v) { p[0] = (u8)v; p[1] = (u8)(v >> 8); }

static void fillInfo(void)
{
    memset(sInfo, 0, sizeof(sInfo));
    put32(sInfo + RA_INFO_OFS_MAGIC, RA_INFO_MAGIC);
    put16(sInfo + RA_INFO_OFS_PROTOCOL, RA_STOCK_PROTOCOL_VERSION);
    put16(sInfo + RA_INFO_OFS_FEATURES, RA_INFO_FEATURE_CONNECT_APP | RA_INFO_FEATURE_SHORT_BLOCK);
    put32(sInfo + RA_INFO_OFS_GAMECODE, APP_GAMECODE);
    put32(sInfo + RA_INFO_OFS_STUB_VERSION, RA_STUB_VERSION);
}

static void onReceive(const u8* data, u32 length)
{
    if (length < 8)
        return;
    u32 magic = get32(data);
    if (magic == RA_WATCH_MAGIC)
    {
        // The companion's first request is the info block. Entries are answered from the info block if
        // they lie in it, else with zeros: there is no game to read.
        u32 count = get16(data + RA_WATCH_OFS_COUNT);
        u32 inBlock = (length - RA_WATCH_OFS_ENTRIES) / RA_WATCH_ENTRY_SIZE;
        if (count > inBlock)
            count = inBlock;
        if (count > 16)
            count = 16;
        for (u32 i = 0; i < count; i++)
        {
            sWatch[2 * i] = get32(data + RA_WATCH_OFS_ENTRIES + i * RA_WATCH_ENTRY_SIZE);
            sWatch[2 * i + 1] = get32(data + RA_WATCH_OFS_ENTRIES + i * RA_WATCH_ENTRY_SIZE + 4) & RA_WATCH_SIZE_MASK;
        }
        sWatchCount = count;
        sListVersion = get16(data + RA_WATCH_OFS_VERSION);
    }
    else if (magic == RA_HELLO_MAGIC && length >= RA_HELLO_SIZE)
    {
        sListVersion = get16(data + RA_HELLO_OFS_VERSION); // echoed: tells the companion we got it
        sLoggedIn = (get16(data + RA_HELLO_OFS_FLAGS) & RA_HELLO_FLAG_LOGGED_IN) != 0;
        for (int i = 0; i < 24; i++)
        {
            char c = (char)data[RA_HELLO_OFS_USER + i];
            sUser[i] = (c >= 0x20 && c < 0x7F) ? c : 0;
            if (c == 0)
                break;
        }
        sUser[24] = 0;
        sHello = true;
    }
}

static void sendFrame(void)
{
    u8* packet = (u8*)sPacket;
    u8* out = packet + RA_FRAME_OFS_PAYLOAD;
    u32 left = 64; // keep frames small: one or two USB packets
    for (u32 i = 0; i < sWatchCount && left > 0; i++)
    {
        u32 address = sWatch[2 * i];
        u32 size = sWatch[2 * i + 1];
        if (size > left)
            size = left;
        for (u32 b = 0; b < size; b++)
        {
            u32 offset = address + b - RA_INFO_VADDR;
            out[b] = offset < RA_INFO_SIZE ? sInfo[offset] : 0;
        }
        out += size;
        left -= size;
    }
    u32 payload = (u32)(out - (packet + RA_FRAME_OFS_PAYLOAD));
    // Off multiples of 64 (the info block alone makes 64): without a short packet at the end Windows holds the
    // data until its read buffer fills (PROTOCOL.md). Extra payload bytes past the list are ignored by the PC.
    if (((RA_FRAME_HEADER_SIZE + payload) & 63) == 0)
    {
        memset(out, 0, 4);
        payload += 4;
    }
    sSeq++;
    put32(packet + RA_FRAME_OFS_MAGIC, RA_FRAME2_MAGIC);
    put32(packet + RA_FRAME_OFS_FRAME, sFrame);
    put32(packet + RA_FRAME_OFS_SEQ, sSeq);
    put16(packet + RA_FRAME_OFS_LIST_VERSION, sListVersion);
    put16(packet + RA_FRAME_OFS_PAYLOAD_LEN, payload);
    put32(packet + RA_FRAME_OFS_SKIP_OWNER, 0);
    put32(packet + RA_FRAME_OFS_SKIP_LOCK, 0);
    put32(packet + RA_FRAME_OFS_SKIP_HOST, 0);
    put32(packet + RA_FRAME_OFS_GAMECODE, APP_GAMECODE);
    dsusb_write(packet, RA_FRAME_HEADER_SIZE + payload);
}

// ---------------------------------------------------------------------------------------------
// Hand-over record (RA_HANDOFF_*), in the firmware's buffer of endpoint RA_HANDOFF_EP
// ---------------------------------------------------------------------------------------------

static u32 sRecordBuffer[128] ALIGN(4);

static bool readHandoff(u32* flags, u8 lineCoding[7])
{
    dsusb_rawReadEndpointBuffer(RA_HANDOFF_EP, sRecordBuffer);
    const u32* r = sRecordBuffer;
    u32 sum = 0;
    for (u32 i = 0; i < RA_HANDOFF_OFS_SUM / 4; i++)
        sum += r[i];
    if (r[0] != RA_HANDOFF_MAGIC || r[1] != ~(u32)RA_HANDOFF_MAGIC || (r[2] & 0xFFFF) != 1 ||
        r[RA_HANDOFF_OFS_SUM / 4] != sum)
        return false;
    *flags = r[2] >> 16;
    memcpy(lineCoding, (const u8*)r + RA_HANDOFF_OFS_LINE_CODING, 7);
    return true;
}

static void clearHandoff(void)
{
    memset(sRecordBuffer, 0, sizeof(sRecordBuffer));
    dsusb_rawWriteEndpointBuffer(RA_HANDOFF_EP, sRecordBuffer);
}

static bool writeHandoff(void)
{
    u32* r = sRecordBuffer;
    memset(sRecordBuffer, 0, sizeof(sRecordBuffer));
    r[0] = RA_HANDOFF_MAGIC;
    r[1] = ~(u32)RA_HANDOFF_MAGIC;
    r[2] = 1 | (dsusb_handoffFlags() << 16);
    memcpy((u8*)r + RA_HANDOFF_OFS_LINE_CODING, dsusb_lineCoding(), 7);
    r[RA_HANDOFF_OFS_SEQ / 4] = sSeq;
    u32 sum = 0;
    for (u32 i = 0; i < RA_HANDOFF_OFS_SUM / 4; i++)
        sum += r[i];
    r[RA_HANDOFF_OFS_SUM / 4] = sum;
    dsusb_rawWriteEndpointBuffer(RA_HANDOFF_EP, sRecordBuffer);

    u32 flags;
    u8 lineCoding[7];
    return readHandoff(&flags, lineCoding);
}

// ---------------------------------------------------------------------------------------------
// Screens
// ---------------------------------------------------------------------------------------------

// The screens' copy.

#define RETURN "Return to Pico Launcher"
#define RULES "Cheats stay off for the next game. Switching the DS off or restarting it ends RA mode."
#define COUNT_RESET "The count resets when the DS is off and the cable is out."

static int plugLift(void)
{
    if (sDialog)
        return UI_PLUG_LIFT_UP; // still under a dialog
    u32 phase = sFrame % PLUG_CYCLE;
    return phase < 60 ? UI_PLUG_LIFT_UP : phase < 70 ? UI_PLUG_LIFT_MID : 0;
}

static void waitingTop(u16* s, const char* pill, const char* title, const char* text)
{
    ui_header(s, UI_PILL_INFO, pill);
    ui_heading(s, title);
    int y = ui_body(s, text, UI_BODY_Y, C_TEXT);
    ui_body(s, RULES, y + 8, C_TEXT);
    ui_footer(s, NULL, RETURN);
}

static void errorTop(u16* s, const char* pill, const char* title, const char* text)
{
    ui_header(s, UI_PILL_ERROR, pill);
    ui_heading(s, title);
    ui_body(s, text, UI_BODY_Y, C_TEXT);
    ui_footer(s, NULL, RETURN);
}

static void whatToDo(u16* s, const char* text)
{
    ui_textPage(s, "What to do", &text, 1, false);
}

static void drawTop(u16* s)
{
    char text[160];
    ui_clear(s, C_GROUND);
    switch (sState)
    {
        case ST_ADOPTED:
            waitingTop(s, "USB already on", "Looking for the DSPicoRA app",
                "USB is still set up from the last start, so no USB start is used. If the app doesn't answer "
                "within 4 seconds, USB starts again.");
            break;
        case ST_WAIT_PC:
            if (gDsUsb.configured)
            {
                waitingTop(s, "USB connected", "Start DSPicoRA on the PC",
                    "The PC has found the DSpico. Waiting for the DSPicoRA app to open its port.");
                break;
            }
            ui_header(s, UI_PILL_INFO, "Waiting for PC");
            ui_heading(s, "Plug in the USB cable");
            {
                int y = ui_body(s, "Connect the DSpico's USB port to your PC. Use a data cable: charge-only "
                                   "cables don't work.", UI_BODY_Y, C_TEXT);
                ui_body(s, RULES, y + 8, C_TEXT);
            }
            if (sInitsUsed >= RA_USB_INITS_LIMIT)
                ui_bottomNote(s, "Last USB start. " COUNT_RESET, C_PILL_WARN_TEXT);
            else
            {
                snprintf(text, sizeof(text), "USB start %lu of %u. " COUNT_RESET, (unsigned long)sInitsUsed,
                    RA_USB_INITS_LIMIT);
                ui_bottomNote(s, text, C_MUTED);
            }
            ui_footer(s, NULL, RETURN);
            break;
        case ST_WAIT_COMPANION:
            waitingTop(s, "Port open", "Waiting for the DSPicoRA app", "The port is open. Waiting for the app to answer.");
            break;
        case ST_CONNECTED:
            if (!sLoggedIn)
            {
                // no countdown: this screen stays until the companion reports a login
                ui_header(s, UI_PILL_WARN, "Not logged in");
                ui_heading(s, "Log in on the PC");
                ui_body(s, "The DSPicoRA app is connected but not logged in to RetroAchievements.", UI_BODY_Y, C_TEXT);
                ui_body(s, "This screen stays until you log in.", 94, C_TEXT);
                ui_footer(s, NULL, RETURN);
                break;
            }
            ui_header(s, UI_PILL_OK, "Connected");
            ui_heading(s, "Ready for achievements");
            ui_text(s, UI_MARGIN, UI_BODY_Y, "Logged in to RetroAchievements as", C_TEXT, false);
            ui_text(s, UI_MARGIN, 76, sUser, C_RA_GOLD, true);
            ui_body(s, "The next game you start can earn achievements in the mode set on the PC.", 96, C_TEXT);
            ui_countdown(s, 130, (CONNECTED_FRAMES - sCountdown + 59) / 60, sCountdown, CONNECTED_FRAMES);
            ui_footer(s, "Close", RETURN);
            break;
        case ST_HANDOFF:
            ui_header(s, UI_PILL_OK, "Connected");
            ui_heading(s, "Starting Pico Launcher");
            break;
        case ST_LIMIT:
            errorTop(s, "USB limit", "USB can't start again",
                "The DSpico firmware allows 3 USB starts per power-up of the cart, and they're used up. With the "
                "cable in, the cart stays on across DS restarts.");
            break;
        case ST_ERROR:
            switch (sErrorKind)
            {
                case ERR_NO_DSPICO:
                    snprintf(text, sizeof(text), "DSPicoRA needs a DSpico, and no cart answered (card ID %s).", sError);
                    errorTop(s, "No DSpico", "No DSpico on the card bus", text);
                    break;
                case ERR_SD_READ:
                    errorTop(s, "SD card", "Can't read the SD card",
                        "DSPicoRA couldn't open the SD card to check the RA loader files.");
                    break;
                case ERR_SD_WRITE:
                    snprintf(text, sizeof(text), "Writing %s failed.", sError);
                    errorTop(s, "SD card", "Can't write to the SD card", text);
                    break;
                case ERR_NO_LAUNCHER:
                    errorTop(s, "Launcher", "Pico Launcher not found",
                        RA_LAUNCHER_PATH " isn't on the SD card, so DSPicoRA can't start Pico Launcher in RA mode.");
                    break;
                case ERR_LAUNCHER:
                    errorTop(s, "Launcher", "Pico Launcher not supported",
                        "This version of " RA_LAUNCHER_PATH " can't be started in RA mode: DSPicoRA doesn't find "
                        "the loader paths it redirects.");
                    break;
                default:
                    errorTop(s, "Hand-over", "Hand-over didn't stick",
                        "The record that hands USB over to the game couldn't be written to the cart.");
                    break;
            }
            break;
    }
}

static void drawBottom(u16* s)
{
    switch (sState)
    {
        case ST_WAIT_PC:
            ui_art(s, gDsUsb.configured ? 0 : plugLift());
            break;
        case ST_LIMIT:
        {
            static const char* const steps[] =
            {
                "Switch the DS off.", "Unplug the DSpico's USB cable.", "Plug it back in.",
                "Switch the DS on and start DSPicoRA.",
            };
            ui_textPage(s, "To get achievements", steps, 4, true);
            break;
        }
        case ST_ERROR:
            switch (sErrorKind)
            {
                case ERR_NO_DSPICO:
                    whatToDo(s, "Switch the DS off, push the cart in firmly and start DSPicoRA again.");
                    break;
                case ERR_SD_READ:
                    whatToDo(s, "Switch the DS off, check that the microSD card sits firmly in the DSpico, and "
                                "start DSPicoRA again.");
                    break;
                case ERR_SD_WRITE:
                    whatToDo(s, "The card may be full or damaged. Free some space on it, then start DSPicoRA again.");
                    break;
                case ERR_NO_LAUNCHER:
                    whatToDo(s, "Put Pico Launcher on the SD card, then start DSPicoRA again.");
                    break;
                case ERR_LAUNCHER:
                    whatToDo(s, "Use a Pico Launcher version that DSPicoRA supports, or update DSPicoRA.");
                    break;
                default:
                    whatToDo(s, "Go back to Pico Launcher and start DSPicoRA again. That uses one USB start.");
                    break;
            }
            break;
        default:
            ui_art(s, 0);
            break;
    }
}

static u32 mix(u32 h, u32 v)
{
    return (h ^ v) * 16777619u;
}

// Redraws a screen when what it shows changed: keys of everything drawn.
static void updateScreens(void)
{
    static u32 lastTop, lastBottom;
    u32 top = 2166136261u;
    top = mix(top, sState);
    top = mix(top, sErrorKind);
    top = mix(top, sDialog);
    top = mix(top, gDsUsb.configured);
    top = mix(top, sInitsUsed);
    top = mix(top, sLoggedIn);
    top = mix(top, sState == ST_CONNECTED ? sCountdown * 230 / CONNECTED_FRAMES : 0); // bar pixels
    top = mix(top, sState == ST_CONNECTED ? (CONNECTED_FRAMES - sCountdown + 59) / 60 : 0);
    for (const char* p = sUser; *p; p++)
        top = mix(top, (u8)*p);
    u32 bottom = mix(mix(mix(2166136261u, sState), sErrorKind), sDialog);
    bottom = mix(bottom, sState == ST_WAIT_PC ? (gDsUsb.configured ? 0 : plugLift()) + 1 : 0);

    bool redrawTop = top != lastTop, redrawBottom = bottom != lastBottom || (sDialog && redrawTop);
    if (sDialog && redrawBottom)
        redrawTop = true; // both sit under the same dim
    if (redrawTop)
        drawTop(ui_top());
    if (redrawBottom)
        drawBottom(ui_bottom());
    if (sDialog && (redrawTop || redrawBottom))
    {
        ui_dim(ui_top());
        ui_dim(ui_bottom());
        ui_dialog(ui_top(), "Return without RA mode?",
            "The next game won't earn achievements. Coming back later uses another USB start.",
            "Return without RA mode", "Stay");
    }
    ui_markDirty(redrawTop, redrawBottom);
    lastTop = top;
    lastBottom = bottom;
}

// ---------------------------------------------------------------------------------------------

static UiFileRow sFileRows[INSTALL_FILE_COUNT];

static void drawFiles(const char* pill, const char* title, const char* text)
{
    u16* s = ui_top();
    ui_clear(s, C_GROUND);
    ui_header(s, UI_PILL_INFO, pill);
    ui_heading(s, title);
    ui_body(s, text, UI_BODY_Y, C_TEXT);
    ui_footer(s, NULL, RETURN);
    ui_fileList(ui_bottom(), "RA loader files", sFileRows, INSTALL_FILE_COUNT);
    ui_markDirty(true, true);
    ui_present();
}

static void onFileProgress(u32 index, InstallFileStatus status)
{
    static const char* const names[] = { "checking", "same", "written" };
    static const u8 colors[] = { C_PILL_INFO_TEXT, C_MUTED, C_PILL_INFO_TEXT };
    sFileRows[index].status = names[status];
    sFileRows[index].color = colors[status];
    ui_fileList(ui_bottom(), "RA loader files", sFileRows, INSTALL_FILE_COUNT);
    ui_markDirty(false, true);
    ui_present();
}

static void leave(void)
{
    if (gDsUsb.started)
        dsusb_stop(); // the PC sees the port go away
    clearHandoff();
    exit(0);
}

static void startFresh(void)
{
    // E8 01: one of the 3 USB inits the stock firmware allows per cart power cycle. dsusb_start refuses
    // the one that would hang the firmware.
    if (!dsusb_start())
    {
        setState(ST_LIMIT);
        return;
    }
    sInitsUsed = dsusb_initsUsed();
    setState(ST_WAIT_PC);
}

static bool installAndCheck(void)
{
    for (u32 i = 0; i < INSTALL_FILE_COUNT; i++)
        sFileRows[i] = (UiFileRow){ install_fileName(i), NULL, C_MUTED };
    drawFiles("Starting", "Getting ready", "Checking the RA loader files in " RA_LOADER_DIR " on the SD card.");
    u32 written;
    InstallResult r = install_files(&written, sError, sizeof(sError), onFileProgress);
    if (r == INSTALL_OK)
        r = install_checkLauncher();
    if (r != INSTALL_OK)
    {
        static const int kinds[] = { 0, ERR_SD_READ, ERR_SD_WRITE, ERR_NO_LAUNCHER, ERR_LAUNCHER };
        setError(kinds[r]);
        return false;
    }
    if (written != 0)
    {
        // a first start (or an update): say what was written, briefly
        char text[120];
        snprintf(text, sizeof(text), "%lu file%s written to " RA_LOADER_DIR ". Pico Launcher's own files on the SD "
            "card are not changed.", (unsigned long)written, written == 1 ? "" : "s");
        drawFiles("Starting", "RA loader installed", text);
        for (int i = 0; i < INSTALLED_FRAMES; i++)
            swiWaitForVBlank();
    }
    return true;
}

static void handOverAndExit(void)
{
    // the controller interrupt is off (every window ends with E8 12), so nothing changes behind our back
    bool ok = writeHandoff();
    if (!ok)
    {
        setError(ERR_HANDOFF);
        return;
    }
    boot_launcherInRaMode();
}

int main(int argc, char** argv)
{
    ui_init();

    REG_EXMEMCNT &= ~ARM7_OWNS_CARD; // card bus to the arm9, where the USB commands run

    const u8 readId[8] = { 0xB8, 0, 0, 0, 0, 0, 0, 0 };
    u32 cardId = card_cmdRead4(readId, CARD_SETTINGS_READ_4);
    fillInfo();
    dsusb_onReceive = onReceive;

    if (cardId == 0 || cardId == 0xFFFFFFFF)
    {
        snprintf(sError, sizeof(sError), "%08lX", (unsigned long)cardId);
        setError(ERR_NO_DSPICO);
    }
    else if (!installAndCheck())
    {
        // installAndCheck set the error
    }
    else
    {
        u32 flags;
        u8 lineCoding[7];
        bool handedOver = readHandoff(&flags, lineCoding);
        clearHandoff(); // a crash from here on must not leave a record behind
        if (handedOver && (flags & RA_HANDOFF_FLAG_CONFIGURED))
        {
            // Started again before a game: the device from the last run may still be up. If the companion
            // answers it, no new USB init is needed.
            dsusb_adopt(flags, lineCoding);
            setState(ST_ADOPTED);
        }
        else
            startFresh();
    }

    for (;;)
    {
        swiWaitForVBlank();
        ui_present(); // what the last frame drew
        sFrame++;
        sStateFrames++;
        scanKeys();
        u32 down = keysDown();

        // B: errors return at once; elsewhere B asks first ("Return without RA mode?", A returns, B stays)
        if (sState == ST_ERROR || sState == ST_LIMIT)
        {
            if (down & KEY_B)
                leave();
        }
        else if (sState != ST_HANDOFF)
        {
            if (sDialog && (down & KEY_A))
                leave();
            if (down & KEY_B)
                sDialog = !sDialog;
            else if (sDialog)
                down &= ~KEY_A;
        }

        if (sState != ST_ERROR && sState != ST_LIMIT)
        {
            dsusb_beginWindow();
            dsusb_process(24, 2);
            bool sending = sState != ST_HANDOFF && sState != ST_WAIT_PC;
            if (sending && gDsUsb.configured && gDsUsb.dtr && !dsusb_txBusy())
                sendFrame();
            dsusb_endWindow();
        }

        switch (sState)
        {
            case ST_ADOPTED:
                if (sHello)
                    setState(ST_CONNECTED);
                else if (sStateFrames >= ADOPT_WAIT_FRAMES)
                    startFresh(); // stale record (the DS restarted since), or the companion is gone
                break;
            case ST_WAIT_PC:
                if (gDsUsb.configured && gDsUsb.dtr)
                    setState(ST_WAIT_COMPANION);
                break;
            case ST_WAIT_COMPANION:
                if (sHello)
                    setState(ST_CONNECTED);
                else if (!gDsUsb.configured || !gDsUsb.dtr)
                    setState(ST_WAIT_PC);
                break;
            case ST_CONNECTED:
                if (!gDsUsb.configured || !gDsUsb.dtr)
                {
                    sHello = false;
                    setState(ST_WAIT_PC);
                }
                else if (!sLoggedIn)
                    sCountdown = 0; // no countdown until someone is logged in (the companion says so again)
                else if (sCountdown >= CONNECTED_FRAMES || (down & KEY_A))
                    setState(ST_HANDOFF);
                else if (!sDialog)
                    sCountdown++;
                break;
            case ST_HANDOFF:
                // the last frame packet out, no control transfer half done: the stub starts from a clean state
                if ((!dsusb_txBusy() && dsusb_ctrlIdle()) || sStateFrames >= HANDOFF_MAX_FRAMES)
                    handOverAndExit();
                break;
        }

        updateScreens();
    }
}
