// DSPicoRA in-game stub for STOCK DSpico firmware ("rausb").
//
// Runs on the arm7 once per VBlank (rausb_entry.s). The DS itself is the USB device: it drives the
// cart's USB controller through the stock firmware commands E8-EB (dspico-firmware docs/commands.md) and
// appears on the PC as the same CDC serial port as the RA firmware's channel. Same watch list and
// frame packet format (protocol/PROTOCOL.md), except that frame packets are variable length
// (RA_FRAME2_MAGIC), so small ones fit in the controller's two packet buffers and go out without
// further help from the DS.
//
// Every queued USB event raises the cartridge IRQ pin, which games read as "card pulled out". The
// controller interrupt (the only producer of events) is therefore enabled only inside a short window
// per frame (E8 11 ... E8 12), the queue is drained inside it, and the arm7's IF bit 20 is cleared
// before returning to the game.
//
// Built as a standalone blob (Makefile, rausb.ld, pack.py) that Pico Loader copies into reserved
// main memory and relocates (RaUsbStubPatch). Its hot path (HOT below) is a second part that the loader
// puts into the arm7 patch space when there is room.

#include "ra_protocol.h"

typedef unsigned char u8;
typedef unsigned short u16;
typedef unsigned int u32;
typedef volatile u8 vu8;
typedef volatile u16 vu16;
typedef volatile u32 vu32;
typedef int bool;
#define true 1
#define false 0

#ifdef RAUSB_HOST_TEST
#include "rausb_host_regs.h" // unit tests on a PC (pico-loader/tests): the registers below are simulated
#else
#define REG_VCOUNT          (*(vu16*)0x04000006)
#define REG_IF              (*(vu32*)0x04000214)
#define REG_AUXSPICNT_HI    (*(vu8*)0x040001A1)
#define REG_ROMCTRL         (*(vu32*)0x040001A4)
#define REG_CARD_CMD_LO     (*(vu32*)0x040001A8) // command bytes 0-3, byte 0 in the low bits (first on the bus)
#define REG_CARD_CMD_HI     (*(vu32*)0x040001AC) // command bytes 4-7
#define REG_CARD_DATA       (*(vu32*)0x04100010)
#endif

// Hot path: the loops that run once per payload byte or bus word every frame (packet build, E9 feed). They go
// into their own section, which the loader puts into the arm7 patch space (wram) when there is room. There the
// arm7 fetches them without waiting for the main RAM bus, which it shares with the arm9 (Thumb code from main RAM
// cost ~2 us per payload byte). They are ARM code: wram is a 32-bit bus, so an ARM instruction costs no more to
// fetch than a Thumb one, and with 13 registers the loops keep their state out of the stack (main RAM); as Thumb
// they spilled 5 stack accesses per watch entry. Hot functions are leaves (no calls out, helpers are always
// inlined). Callers reach them as long calls (address in a register, bx): wram is out of BL range of main RAM.
#ifdef RAUSB_HOST_TEST
#define HOT __attribute__((noinline))
#else
#define HOT __attribute__((section(".hot"), long_call, noinline, target("arm")))
#endif
#define INLINE static inline __attribute__((always_inline))

// Word and halfword views of byte buffers, for copies whose alignment was checked
typedef u16 __attribute__((may_alias)) u16a;
typedef u32 __attribute__((may_alias)) u32a;
#define IRQ_CARD_LINE       (1u << 20)
#define ROMCTRL_BUSY        0x80000000u
#define ROMCTRL_DATA_READY  0x00800000u

#define SETTINGS_NONE       0xA0406000u
#define SETTINGS_READ_4     0xA7446000u
#define SETTINGS_READ_512   0xA1444000u
#define SETTINGS_WRITE_512  0xE1486000u

// ---------------------------------------------------------------------------------------------
// Parameters, filled in by the loader (RaUsbStubPatch). Must stay in .data, at a fixed layout.
// ---------------------------------------------------------------------------------------------

typedef struct
{
    u32 magic;          // RAUSB_PARAMS_MAGIC, checked by the loader
    u32 cardLock;       // address of the SDK card lock word (read by rausb_entry.s at offset 4)
    u32 gameCode;
    u32 latencyClocks;  // ROMCTRL bits 0-12 for EB/EA/E9: the firmware answers after the 2nd command word
    u32 maxEventsPerFrame;
    u32 mode;           // RAUSB_MODE_*, chosen by the loader (diagnostics)
    u32 trampSkipsPtr;  // the wram trampoline's counter of frames it didn't call us (stub looked damaged)
    u32 sdBusy;         // non-zero while the loader's DSpico SD routines run (save access on the arm7
                        // doesn't always hold the SDK card lock); rausb_entry.s reports it as status 3
    u32 romHashValid;   // 1 when romHash holds the RetroAchievements game hash (computed by the arm7 loader)
    u32 romHash[4];     // MD5 bytes in order
    u32 handoff;        // RAUSB_HANDOFF_VALID | RA_HANDOFF_FLAG_*: the Connect App's USB device to take over
    u32 lineCoding[2];  // CDC line coding from the hand-over record (7 bytes)
    u32 cheatsOff;      // 1 when the launcher asked for cheats and the loader left them out
} rausb_params_t;

#define RAUSB_PARAMS_MAGIC 0x33505552 // "RUP3" (v3 adds the hand-over; the loader refuses other layouts)
#define RAUSB_HANDOFF_VALID 0x80000000u

#define RAUSB_MODE_NORMAL       0
#define RAUSB_MODE_MIN_ENTRY    1 // the loader hooks rausb_entry_min instead; never reaches C
#define RAUSB_MODE_RETURN       2 // rausb_frame returns at once
#define RAUSB_MODE_NO_USB       3 // card access and black box records only, no USB init

__attribute__((section(".data"), used))
// latency 0x60 (14 us): 2x the lowest value that worked in the test ROM's sweep (0x030); 0x020 hung the cart
rausb_params_t rausb_params = { RAUSB_PARAMS_MAGIC, 0, 0, 0x60, 24, RAUSB_MODE_NORMAL, 0, 0, 0, { 0, 0, 0, 0 },
                                0, { 0, 0 }, 0 };

// ---------------------------------------------------------------------------------------------
// Small helpers (no libc in the blob)
// ---------------------------------------------------------------------------------------------

void* memcpy(void* dst, const void* src, u32 length)
{
    u8* d = dst;
    const u8* s = src;
    while (length--)
        *d++ = *s++;
    return dst;
}

void* memset(void* dst, int value, u32 length)
{
    u8* d = dst;
    while (length--)
        *d++ = (u8)value;
    return dst;
}

static void waitScanlines(u32 lines)
{
    u16 line = REG_VCOUNT;
    while (lines--)
    {
        while (REG_VCOUNT == line)
            ;
        line = REG_VCOUNT;
    }
}

// ---------------------------------------------------------------------------------------------
// Window cost measurement (diagnostics, off until the PC turns it on with a tune block)
//
// The stub keeps a statistics block that the PC reads like game RAM: watch entries at
// RAUSB_STATS_VADDR + offset return its bytes. Times are ticks of an arm7
// timer at 33.51 MHz / 64 (1.91 us). The timer is borrowed only inside the window (IRQs off) and
// only if the game has it stopped; its control register is restored afterwards. Its reload value
// can't be read back, so it is left at 0: harmless for a game that sets the reload before it starts
// a timer (libnds and the SDK both do), which is why timing is opt-in.
// ---------------------------------------------------------------------------------------------

#define RAUSB_STATS_VADDR   0x0F000000u // outside main RAM, so older stubs just send zeros
#define RAUSB_STATS_MAGIC   0x41545352  // "RSTA"
#define RAUSB_TUNE_MAGIC    0x31544152  // "RAT1": u32 magic, u32 key, u32 value (12 bytes, one short packet)

#define TUNE_LATENCY        1 // latencyClocks, 0x40..0x1FFF
#define TUNE_IDLE_POLLS     2 // empty EB reads that end the event loop, 1..8
#define TUNE_TIMING         3 // 1 = measure (resets the statistics), 0 = off
#define TUNE_RESET_STATS    4
#define TUNE_DEBUG_INTERVAL 5 // frames between black box records, 1..65535
#define TUNE_LAST_STOP      6 // 1 = an event with the firmware's "queue now empty" flag ends the loop
#define TUNE_TX_WAIT        7 // scanlines the window stays open for a long frame packet to finish, 0..8 (0 = off)

#ifndef RAUSB_HOST_TEST
#define TM_CNT_L(n)         (*(vu16*)(0x04000100 + 4 * (n)))
#define TM_CNT_H(n)         (*(vu16*)(0x04000102 + 4 * (n)))
#endif
#define TM_DIV_64           0x0001
#define TM_CASCADE          0x0004
#define TM_ENABLE           0x0080

typedef struct
{
    u32 magic;          // 0x00 RAUSB_STATS_MAGIC
    u32 timer;          // 0x04 arm7 timer used for the last window, 0xFF = none (timing off, or all in use)
    u32 windows;        // 0x08 windows timed
    u32 lastTicks;      // 0x0C whole window (E8 11 .. E8 12, plus the black box record if one was due)
    u32 maxTicks;       // 0x10
    u32 sumTicks;       // 0x14
    u32 pollTicks;      // 0x18 sum: EB reads and event handling
    u32 buildTicks;     // 0x1C sum: building frame packets (reading the watched RAM)
    u32 sendTicks;      // 0x20 sum: E9 of frame packets
    u32 debugTicks;     // 0x24 sum: black box records
    u32 ebReads;        // 0x28 EB commands (in timed windows)
    u32 idleReads;      // 0x2C EB commands that found the queue empty
    u32 lastStops;      // 0x30 event loops ended by the "queue now empty" flag
    u32 latency;        // 0x34 latencyClocks now
    u32 idlePolls;      // 0x38
    u32 tunes;          // 0x3C tune blocks applied
    u32 over[4];        // 0x40 windows longer than 128, 256, 512, 1024 us
    u32 txWaits;        // 0x50 windows that waited for a long frame packet (counted with timing off too)
    u32 txWaitDone;     // 0x54 ... and saw it complete inside the window
    u32 txWaitLines;    // 0x58 sum of scanlines waited
    u32 txWaitLimit;    // 0x5C TUNE_TX_WAIT now
    u32 hotCode;        // 0x60 where the hot path runs (HOT): arm7 wram (0x037F8000..0x0380FFFF) or main RAM
} rausb_stats_t;        // 0x64 bytes

// The firmware loads at most 2 USB packets (128 bytes) of a transfer at once, and refills only from its USB IRQ,
// which runs only between E8 11 and E8 12 (our window). A longer frame packet then took 2+ windows, so Beyblade's
// 305-byte packets reached the PC at 30/s. Waiting a few scanlines with the IRQ on lets the host take the rest.
#define TX_PRELOAD_BYTES    128
// The wait ends as soon as the transfer completes, so the limit only matters for packets that need it. Super Monkey
// Ball with the hot path in wram (2026-12-04): 304-byte packets 62% of frames at 4 lines (391 us per window), 94% at
// 5, 100% at 6 (688 us); 264-byte packets of 60 small entries 91% at 4 (637 us), 100% at 5 and 6 (780 us). Before
// the hot path the slower E9 kept the window open longer, and 4 lines reached 93-99% at 790-1260 us.
#define TX_WAIT_DEFAULT     6

static rausb_stats_t sStats = { RAUSB_STATS_MAGIC, 0xFF, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x60, 2, 0, { 0, 0, 0, 0 },
                                0, 0, 0, TX_WAIT_DEFAULT, 0 };
static u32 sTxWait = TX_WAIT_DEFAULT; // TUNE_TX_WAIT
static u8 sTiming;              // TUNE_TIMING
static u8 sLastStop = 1;        // TUNE_LAST_STOP
static u32 sIdlePolls = 2;      // TUNE_IDLE_POLLS
static u32 sDebugInterval = 60; // TUNE_DEBUG_INTERVAL
static int sTimer = -1;
static u16 sTimerSavedCnt;

// Picks a stopped timer whose successor doesn't count its overflows (cascade), and starts it.
static void timingBegin(void)
{
    sTimer = -1;
    if (!sTiming)
        return;
    for (int n = 3; n >= 0; n--)
    {
        if (TM_CNT_H(n) & TM_ENABLE)
            continue;
        if (n < 3 && (TM_CNT_H(n + 1) & (TM_ENABLE | TM_CASCADE)) == (TM_ENABLE | TM_CASCADE))
            continue;
        sTimer = n;
        break;
    }
    if (sTimer < 0)
        return;
    sTimerSavedCnt = TM_CNT_H(sTimer);
    TM_CNT_L(sTimer) = 0;                       // reload: counts 0..0xFFFF, 125 ms before it wraps
    TM_CNT_H(sTimer) = TM_ENABLE | TM_DIV_64;   // no IRQ
}

static u32 timingNow(void)
{
    return sTimer < 0 ? 0 : TM_CNT_L(sTimer);
}

static u32 timingSince(u32 start)
{
    return sTimer < 0 ? 0 : (u16)(TM_CNT_L(sTimer) - start);
}

static void timingEnd(u32 windowStart)
{
    sStats.timer = sTimer < 0 ? 0xFF : (u32)sTimer;
    if (sTimer < 0)
        return;
    u32 ticks = timingSince(windowStart);
    TM_CNT_H(sTimer) = sTimerSavedCnt; // stopped again, other bits as the game left them
    sTimer = -1;
    sStats.windows++;
    sStats.lastTicks = ticks;
    sStats.sumTicks += ticks;
    if (ticks > sStats.maxTicks)
        sStats.maxTicks = ticks;
    // 128 us = 67 ticks
    if (ticks > 67)
        sStats.over[0]++;
    if (ticks > 134)
        sStats.over[1]++;
    if (ticks > 268)
        sStats.over[2]++;
    if (ticks > 536)
        sStats.over[3]++;
}

HOT static void cardWrite512(u32 cmdLo, u32 cmdHi, const u32* src, u32 words, u32 settings);

static void noteHotCode(void)
{
    sStats.hotCode = (u32)cardWrite512 & ~1u; // a Thumb function's address has bit 0 set
}

static void resetStats(void)
{
    u32 tunes = sStats.tunes;
    memset(&sStats, 0, sizeof(sStats));
    sStats.magic = RAUSB_STATS_MAGIC;
    sStats.timer = 0xFF;
    sStats.tunes = tunes;
    sStats.txWaitLimit = sTxWait;
    noteHotCode();
}

static void applyTune(u32 key, u32 value)
{
    switch (key)
    {
        case TUNE_LATENCY:
            // 0x020 hung the cart firmware in the test ROM's sweep (0x030 worked): keep a margin
            if (value >= 0x40 && value <= 0x1FFF)
                rausb_params.latencyClocks = value;
            break;
        case TUNE_IDLE_POLLS:
            if (value >= 1 && value <= 8)
                sIdlePolls = value;
            break;
        case TUNE_TIMING:
            sTiming = value != 0;
            resetStats();
            break;
        case TUNE_RESET_STATS:
            resetStats();
            break;
        case TUNE_DEBUG_INTERVAL:
            if (value >= 1 && value <= 0xFFFF)
                sDebugInterval = value;
            break;
        case TUNE_LAST_STOP:
            sLastStop = value != 0;
            break;
        case TUNE_TX_WAIT:
            if (value > 8)
                return;
            sTxWait = value;
            sStats.txWaitLimit = value;
            break;
        default:
            return;
    }
    sStats.tunes++;
}

// ---------------------------------------------------------------------------------------------
// Card bus
// ---------------------------------------------------------------------------------------------

// A card command is 8 bytes; the code passes them as the two words of the command register.
#define CMD_LO(b0, b1, b2, b3) ((u32)(b0) | (u32)(b1) << 8 | (u32)(b2) << 16 | (u32)(b3) << 24)

// Bytes 4-7 of the E8-EB commands carry a big-endian u32 (length or argument)
INLINE u32 cmdHi(u32 value)
{
    return (value >> 24) | ((value >> 8) & 0xFF00) | ((value & 0xFF00) << 8) | (value << 24);
}

INLINE void cardStart(u32 cmdLo, u32 cmdHigh, u32 settings)
{
    while (REG_ROMCTRL & ROMCTRL_BUSY)
        ;
    REG_CARD_CMD_LO = cmdLo;
    REG_CARD_CMD_HI = cmdHigh;
    REG_ROMCTRL = settings;
}

static void cardNone(u32 cmdLo, u32 cmdHigh)
{
    cardStart(cmdLo, cmdHigh, SETTINGS_NONE);
    while (REG_ROMCTRL & ROMCTRL_BUSY)
        ;
}

static u32 cardRead4(u32 cmdLo, u32 cmdHigh, u32 settings)
{
    u32 value = 0;
    cardStart(cmdLo, cmdHigh, settings);
    for (;;)
    {
        u32 ctrl = REG_ROMCTRL;
        if (ctrl & ROMCTRL_DATA_READY)
            value = REG_CARD_DATA;
        if (!(ctrl & ROMCTRL_BUSY))
            return value;
    }
}

static void cardRead512(u32 cmdLo, u32 cmdHigh, u32* dst, u32 settings)
{
    u32* end = dst + 128;
    cardStart(cmdLo, cmdHigh, settings);
    for (;;)
    {
        u32 ctrl = REG_ROMCTRL;
        if (ctrl & ROMCTRL_DATA_READY)
        {
            u32 word = REG_CARD_DATA;
            if (dst < end)
                *dst++ = word;
        }
        if (!(ctrl & ROMCTRL_BUSY))
            return;
    }
}

// The firmware always takes 512 bytes: `words` words from src, then zeros, so callers need no 512-byte staging
// copy. The DS clocks each word out only after it was written to the data register (the bus waits for the CPU),
// so this loop sets the pace: ~0.6 us per word is the bus itself at this clock, the rest is CPU time.
HOT static void cardWrite512(u32 cmdLo, u32 cmdHigh, const u32* src, u32 words, u32 settings)
{
    if (words > 128)
        words = 128;
    u32 zeros = 128 - words;
    cardStart(cmdLo, cmdHigh, settings);
    while (words)
    {
        u32 ctrl = REG_ROMCTRL;
        if (ctrl & ROMCTRL_DATA_READY)
        {
            REG_CARD_DATA = *src++;
            words--;
        }
        else if (!(ctrl & ROMCTRL_BUSY))
            return; // ended early (can't happen with a 512-byte block): don't wait for data requests forever
    }
    while (zeros)
    {
        u32 ctrl = REG_ROMCTRL;
        if (ctrl & ROMCTRL_DATA_READY)
        {
            REG_CARD_DATA = 0;
            zeros--;
        }
        else if (!(ctrl & ROMCTRL_BUSY))
            return;
    }
    while (REG_ROMCTRL & ROMCTRL_BUSY)
        ;
}

// ---------------------------------------------------------------------------------------------
// Firmware USB interface (stock E8-EB)
// ---------------------------------------------------------------------------------------------

#define SUB_INIT                0x01
#define SUB_EP_CLOSE_ALL        0x08
#define SUB_EP_STALL            0x09
#define SUB_FINISH_SET_ADDRESS  0x0C
#define SUB_EP_OPEN             0x0D
#define SUB_CLEAR_EVENT_QUEUE   0x0E
#define SUB_BEGIN_TRANSFER      0x10
#define SUB_INTERRUPT_ENABLE    0x11
#define SUB_INTERRUPT_DISABLE   0x12

#define EVENT_LAST_FLAG         0x80000000u
#define EVENT_BUS_RESET         1
#define EVENT_UNPLUGGED         2
#define EVENT_SUSPEND           3
#define EVENT_RESUME            4
#define EVENT_SOF               0x20000000u
#define EVENT_XFER_COMPLETE     0x30000000u
#define EVENT_SETUP_RECEIVED    0x40000000u

#define EP_NOTIFY   0x81
#define EP_OUT      0x02
#define EP_IN       0x82
#define BULK_SIZE   64
#define EP0_SIZE    64

static u32 sBlock[128];     // 512 byte card transfer block, also where frame packets are built
static u32 sWatch[128];     // adopted watch list (RAW1 block)

static u32 latency(void)
{
    return rausb_params.latencyClocks & 0x1FFF;
}

static void usbCommand(u8 sub, u8 b2, u8 b3, u32 tail)
{
    cardNone(CMD_LO(0xE8, sub, b2, b3), cmdHi(tail));
}

static u32 usbGetEvent(void)
{
    return cardRead4(CMD_LO(0xEB, 0, 0, 0), 0, SETTINGS_READ_4 | latency());
}

static void usbWrite(u8 ep, const void* data, u32 length)
{
    if (length == 0)
    {
        cardNone(CMD_LO(0xE9, 0, ep, 1), 0); // zero length transfer, no payload
        return;
    }
    if (length > RA_BLOCK_SIZE)
        length = RA_BLOCK_SIZE;
    if ((u32)data & 3)
    {
        memcpy(sBlock, data, length);
        data = sBlock;
    }
    // the bytes past `length` in the last word are clocked out too, but the transfer stops at `length`
    cardWrite512(CMD_LO(0xE9, 0, ep, 1), cmdHi(length), data, (length + 3) >> 2, SETTINGS_WRITE_512 | latency());
}

static void usbRead(u8 ep, u32* dst512)
{
    cardRead512(CMD_LO(0xEA, 0, ep, 0), 0, dst512, SETTINGS_READ_512 | latency());
}

static void beginTransfer(u8 ep, u32 length)
{
    usbCommand(SUB_BEGIN_TRANSFER, ep, 0, length);
}

// USB init counter (RA_USB_INITS_* in ra_protocol.h): the stock firmware hangs on its 4th E8 01 since the cart
// powered up. Shared with dspicora.nds and the USB test ROM. Uses sBlock, which is free before the first window.
static u32 readUsbInits(void)
{
    usbRead(RA_USB_INITS_EP, sBlock);
    if (sBlock[0] == RA_USB_INITS_MAGIC && sBlock[1] == ~(u32)RA_USB_INITS_MAGIC && sBlock[3] == ~sBlock[2])
        return sBlock[2];
    return 0; // all zero: no init since the cart powered up
}

// Counts the E8 01 about to be sent. False if the limit is reached or the record didn't stick: then no init.
static bool countUsbInit(void)
{
    u32 used = readUsbInits();
    if (used >= RA_USB_INITS_LIMIT)
        return false;
    sBlock[0] = RA_USB_INITS_MAGIC;
    sBlock[1] = ~(u32)RA_USB_INITS_MAGIC;
    sBlock[2] = used + 1;
    sBlock[3] = ~(used + 1);
    // 512 bytes into the endpoint buffer, no transfer
    cardWrite512(CMD_LO(0xE9, 0, RA_USB_INITS_EP, 0), cmdHi(512), sBlock, 4, SETTINGS_WRITE_512 | latency());
    return readUsbInits() == used + 1;
}

// ---------------------------------------------------------------------------------------------
// Device
// ---------------------------------------------------------------------------------------------

static const u8 sDeviceDescriptor[18] =
{
    18, 1, 0x00, 0x02, 0xEF, 0x02, 0x01, EP0_SIZE,
    RA_USB_VID & 0xFF, RA_USB_VID >> 8, RA_USB_PID & 0xFF, RA_USB_PID >> 8,
    0x01, 0x01, 1, 2, 3, 1
};

#define CONFIG_TOTAL_LENGTH 75
static const u8 sConfigDescriptor[CONFIG_TOTAL_LENGTH] =
{
    9, 2, CONFIG_TOTAL_LENGTH, 0, 2, 1, 0, 0x80, 50,
    8, 11, 0, 2, 0x02, 0x02, 0x00, 0,
    9, 4, 0, 0, 1, 0x02, 0x02, 0x00, 0,
    5, 0x24, 0x00, 0x20, 0x01,
    5, 0x24, 0x01, 0x00, 1,
    4, 0x24, 0x02, 0x02,
    5, 0x24, 0x06, 0, 1,
    7, 5, EP_NOTIFY, 3, 8, 0, 16,
    9, 4, 1, 0, 2, 0x0A, 0x00, 0x00, 0,
    7, 5, EP_OUT, 2, BULK_SIZE, 0, 0,
    7, 5, EP_IN, 2, BULK_SIZE, 0, 0,
};

// string descriptors 1..3, NUL separated
static const char sStrings[] = "DSPicoRA\0DSpico RA channel (DS-driven)\0RA0002\0";

enum { CTRL_IDLE, CTRL_DATA_IN, CTRL_DATA_OUT, CTRL_STATUS_IN, CTRL_STATUS_OUT };

static u8 sStarted, sConfigured, sDtr, sSuspended, sTxBusy, sRxArmed;
static u8 sAdopted, sDormant; // took over the Connect App's device; gave up on it (stale hand-over record)
static u8 sCtrlStage, sBmRequestType, sBRequest, sAddressPending, sPendingAddress, sCtrlNeedsZlp;
static u16 sWValue, sWIndex, sWLength;
static u8 sCtrlData[128] __attribute__((aligned(4))); // pieces start at multiples of 64: word aligned
static u32 sCtrlLength, sCtrlOffset;
static u8 sLineCoding[7] = { 0x00, 0xC2, 0x01, 0x00, 0, 0, 8 };

// statistics, sent in every frame packet
static u32 sWindows, sEvents, sSetups, sStage, sMaxWindowLines, sDebugWrites, sOwnedFrames;
static u32 sVblanks, sSeq, sSkipOwner, sSkipLock, sSkipHost, sSkipSd;
static u16 sListVersion, sListCount;

static void resetDeviceState(void)
{
    sConfigured = false;
    sDtr = false;
    sCtrlStage = CTRL_IDLE;
    sAddressPending = false;
    sTxBusy = false;
    sRxArmed = false;
}

static void ctrlStall(void)
{
    usbCommand(SUB_EP_STALL, 0x80, 0, 0);
    usbCommand(SUB_EP_STALL, 0x00, 0, 0);
    sCtrlStage = CTRL_IDLE;
}

// EP0 is single buffered in the firmware: one packet per transfer
static void ctrlSendNextPiece(void)
{
    u32 piece = sCtrlLength - sCtrlOffset;
    if (piece > EP0_SIZE)
        piece = EP0_SIZE;
    usbWrite(0x80, sCtrlData + sCtrlOffset, piece);
    sCtrlOffset += piece;
}

static void ctrlDataIn(const void* data, u32 length)
{
    if (length > sWLength)
        length = sWLength;
    if (length > sizeof(sCtrlData))
        length = sizeof(sCtrlData);
    memcpy(sCtrlData, data, length);
    sCtrlLength = length;
    sCtrlOffset = 0;
    sCtrlNeedsZlp = length < sWLength && (length % EP0_SIZE) == 0;
    sCtrlStage = CTRL_DATA_IN;
    ctrlSendNextPiece();
}

static void ctrlStatusIn(void)
{
    sCtrlStage = CTRL_STATUS_IN;
    beginTransfer(0x80, 0);
}

static void armRx(void)
{
    beginTransfer(EP_OUT, RA_BLOCK_SIZE);
    sRxArmed = true;
}

static bool getStringDescriptor(u32 index)
{
    static u8 desc[2 + 2 * 40];
    u32 length = 2;
    if (index == 0)
    {
        desc[2] = 0x09;
        desc[3] = 0x04;
        length = 4;
    }
    else
    {
        const char* s = sStrings;
        for (u32 i = 1; i < index; i++)
        {
            while (*s)
                s++;
            s++;
            if (s >= sStrings + sizeof(sStrings) - 1)
                return false;
        }
        if (s >= sStrings + sizeof(sStrings) - 1)
            return false;
        while (*s && length < sizeof(desc))
        {
            desc[length++] = (u8)*s++;
            desc[length++] = 0;
        }
    }
    desc[0] = (u8)length;
    desc[1] = 3;
    ctrlDataIn(desc, length);
    return true;
}

static bool handleStandardRequest(void)
{
    static const u8 zero2[2] = { 0, 0 };
    u8 value;
    switch (sBRequest)
    {
        case 6: // GET_DESCRIPTOR
            switch (sWValue >> 8)
            {
                case 1: ctrlDataIn(sDeviceDescriptor, sizeof(sDeviceDescriptor)); return true;
                case 2: ctrlDataIn(sConfigDescriptor, sizeof(sConfigDescriptor)); return true;
                case 3: return getStringDescriptor(sWValue & 0xFF);
                default: return false;
            }
        case 5: // SET_ADDRESS, applied after the status stage
            sPendingAddress = sWValue & 0x7F;
            sAddressPending = true;
            ctrlStatusIn();
            return true;
        case 9: // SET_CONFIGURATION
            if (sWValue == 1)
            {
                if (!sConfigured)
                {
                    usbCommand(SUB_EP_OPEN, EP_NOTIFY, 3, 8);
                    usbCommand(SUB_EP_OPEN, EP_OUT, 2, BULK_SIZE);
                    usbCommand(SUB_EP_OPEN, EP_IN, 2, BULK_SIZE);
                    sConfigured = true;
                    sTxBusy = false;
                    armRx();
                }
            }
            else
            {
                usbCommand(SUB_EP_CLOSE_ALL, 0, 0, 0);
                sConfigured = false;
                sDtr = false;
            }
            ctrlStatusIn();
            return true;
        case 8: // GET_CONFIGURATION
            value = sConfigured ? 1 : 0;
            ctrlDataIn(&value, 1);
            return true;
        case 0: // GET_STATUS
            ctrlDataIn(zero2, 2);
            return true;
        case 10: // GET_INTERFACE
            value = 0;
            ctrlDataIn(&value, 1);
            return true;
        case 11: // SET_INTERFACE
        case 1:  // CLEAR_FEATURE
        case 3:  // SET_FEATURE
            ctrlStatusIn();
            return true;
        default:
            return false;
    }
}

static bool handleClassRequest(void)
{
    switch (sBRequest)
    {
        case 0x20: // SET_LINE_CODING
            if (sWLength == 0 || sWLength > EP0_SIZE)
                return false;
            sCtrlStage = CTRL_DATA_OUT;
            beginTransfer(0x00, sWLength);
            return true;
        case 0x21: // GET_LINE_CODING
            ctrlDataIn(sLineCoding, sizeof(sLineCoding));
            return true;
        case 0x22: // SET_CONTROL_LINE_STATE
            sDtr = (sWValue & 1) != 0;
            ctrlStatusIn();
            return true;
        case 0x23: // SEND_BREAK
            ctrlStatusIn();
            return true;
        default:
            return false;
    }
}

static void onSetup(u32 word0, u32 word1)
{
    sBmRequestType = (u8)((((word0 >> 29) & 1) << 7) | ((word1 >> 24) & 0x7F));
    sBRequest = (u8)(word1 >> 16);
    sWValue = (u16)word1;
    sWIndex = (u16)word0;
    sWLength = (u16)((word0 >> 16) & 0x1FFF);
    sCtrlStage = CTRL_IDLE;

    bool handled = false;
    switch ((sBmRequestType >> 5) & 3)
    {
        case 0: handled = handleStandardRequest(); break;
        case 1: handled = handleClassRequest(); break;
    }
    if (!handled)
        ctrlStall();
}

// Info block at RA_INFO_VADDR: protocol version, features and the game hash, so the PC can identify the
// game with an ordinary watch list. Filled in once, at USB init.
static u8 sInfo[RA_INFO_SIZE] __attribute__((aligned(4)));

// Where the bytes of a watch entry come from: main RAM, or one of the stub's virtual blocks. 0 = invalid.
INLINE const u8* watchSource(u32 address, u32 size)
{
    if (address >= RA_WATCH_ADDR_MIN && address < RA_WATCH_ADDR_END && size <= RA_WATCH_ADDR_END - address)
        return (const u8*)address;
    if (address - RAUSB_STATS_VADDR <= sizeof(sStats) && size <= sizeof(sStats) - (address - RAUSB_STATS_VADDR))
        return (const u8*)&sStats + (address - RAUSB_STATS_VADDR);
    if (address - RA_INFO_VADDR <= RA_INFO_SIZE && size <= RA_INFO_SIZE - (address - RA_INFO_VADDR))
        return sInfo + (address - RA_INFO_VADDR);
    return 0;
}

// The adopted list, decoded once so the per-frame copy does little per entry (it runs from main RAM with the
// arm7 held, ~20 us per entry before; a window of ~1.5-2 ms shifted Super Monkey Ball's horizon split by a line).
// Each entry is two words in place of the wire entry: an absolute entry's address becomes its source pointer
// (0 = sent as zeros); a relative entry keeps its offset. The size is clipped to the payload limit here.
#define WATCH_OP_CLIPPED    0x20000000u // internal: the size was cut at RA_FRAME_PAYLOAD_MAX
static u16 sOpCount;

static void adoptWatchList(u32 length)
{
    if (sBlock[0] != RA_WATCH_MAGIC)
        return;
    // bytes past `length` are stale, the count below excludes them
    for (u32 i = 0; i < (length + 3) >> 2; i++)
        sWatch[i] = sBlock[i];
    const u8* block = (const u8*)sWatch;
    sListVersion = (u16)(block[RA_WATCH_OFS_VERSION] | (block[RA_WATCH_OFS_VERSION + 1] << 8));
    u32 count = block[RA_WATCH_OFS_COUNT] | (block[RA_WATCH_OFS_COUNT + 1] << 8);
    u32 maxCount = RA_WATCH_MAX_ENTRIES;
    u32 inBlock = 0;
    for (u32 end = RA_WATCH_OFS_ENTRIES + RA_WATCH_ENTRY_SIZE; end <= length; end += RA_WATCH_ENTRY_SIZE)
        inBlock++; // (length - 8) / 8 without a division (no libgcc in the blob)
    if (inBlock < maxCount)
        maxCount = inBlock;
    sListCount = (u16)(count > maxCount ? maxCount : count);

    // Entries start at a word boundary (RA_WATCH_OFS_ENTRIES), and the DS is little-endian like the wire.
    u32* op = sWatch + RA_WATCH_OFS_ENTRIES / 4;
    u32 left = RA_FRAME_PAYLOAD_MAX;
    u32 n = 0;
    for (; n < sListCount && left > 0; n++, op += 2)
    {
        u32 sizeWord = op[1];
        u32 size = sizeWord & RA_WATCH_SIZE_MASK;
        u32 flags = sizeWord & (RA_WATCH_FLAG_SET_BASE | RA_WATCH_FLAG_RELATIVE);
        if (size > left)
        {
            size = left;
            flags |= WATCH_OP_CLIPPED;
        }
        left -= size;
        if (!(flags & RA_WATCH_FLAG_RELATIVE))
            op[0] = (u32)watchSource(op[0], size);
        op[1] = flags | size;
    }
    sOpCount = (u16)n;
}

static void onXferComplete(u8 ep, u32 length)
{
    switch (ep)
    {
        case 0x80:
            if (sCtrlStage == CTRL_DATA_IN)
            {
                if (sCtrlOffset < sCtrlLength)
                {
                    ctrlSendNextPiece();
                }
                else if (sCtrlNeedsZlp)
                {
                    sCtrlNeedsZlp = false;
                    beginTransfer(0x80, 0);
                }
                else
                {
                    sCtrlStage = CTRL_STATUS_OUT;
                    beginTransfer(0x00, 0);
                }
            }
            else if (sCtrlStage == CTRL_STATUS_IN)
            {
                if (sAddressPending)
                {
                    sAddressPending = false;
                    usbCommand(SUB_FINISH_SET_ADDRESS, sPendingAddress, 0, 0);
                }
                sCtrlStage = CTRL_IDLE;
            }
            break;
        case 0x00:
            if (sCtrlStage == CTRL_DATA_OUT)
            {
                if (sBRequest == 0x20 && length >= sizeof(sLineCoding))
                {
                    usbRead(0x00, sBlock);
                    memcpy(sLineCoding, sBlock, sizeof(sLineCoding));
                }
                ctrlStatusIn();
            }
            else if (sCtrlStage == CTRL_STATUS_OUT)
            {
                sCtrlStage = CTRL_IDLE;
            }
            break;
        case EP_IN:
            sTxBusy = false;
            break;
        case EP_OUT:
            sRxArmed = false;
            // Short blocks (8 + 8 * count bytes) are accepted too: a block under 64 bytes is one short USB
            // packet, which the controller takes at any time. A full 512-byte block needs 8 packets, and
            // every packet after the first needs the controller IRQ, which only runs inside our window,
            // so it took ~20-30 frames (and NAKed OUT retries starved the frame packets meanwhile).
            if (length >= RA_WATCH_OFS_ENTRIES && length <= RA_BLOCK_SIZE)
            {
                usbRead(EP_OUT, sBlock);
                if (sBlock[0] == RAUSB_TUNE_MAGIC && length >= 12)
                    applyTune(sBlock[1], sBlock[2]);
                else
                    adoptWatchList(length);
            }
            if (sConfigured)
                armRx();
            break;
    }
}

// Returns the firmware's "queue is empty now" flag of the last word read (bit 31). A setup event is
// two words, and only the second one can carry it.
static bool handleEvent(u32 raw)
{
    u32 event = raw & ~EVENT_LAST_FLAG;
    // The RP2040 reports a suspend while the bus is still idle right after connecting (datasheet
    // 4.1.2.6.4) and no resume follows when the host then starts the bus with a reset. Any traffic
    // means we're not suspended.
    if (event & EVENT_SETUP_RECEIVED)
    {
        sSuspended = false;
        u32 word1 = usbGetEvent();
        sStats.ebReads++;
        onSetup(event, word1 & ~EVENT_LAST_FLAG);
        return (word1 & EVENT_LAST_FLAG) != 0;
    }
    else if ((event & EVENT_XFER_COMPLETE) == EVENT_XFER_COMPLETE)
    {
        sSuspended = false;
        onXferComplete((u8)event, (event >> 8) & 0xFFFFF);
    }
    else if (event & EVENT_SOF)
        ;
    else if (event == EVENT_BUS_RESET || event == EVENT_UNPLUGGED)
    {
        resetDeviceState();
        sSuspended = false;
    }
    else if (event == EVENT_SUSPEND)
        sSuspended = true;
    else if (event == EVENT_RESUME)
        sSuspended = false;
    return (raw & EVENT_LAST_FLAG) != 0;
}

// ---------------------------------------------------------------------------------------------
// Frame packet
// ---------------------------------------------------------------------------------------------

static void put32(u8* p, u32 v) { p[0] = (u8)v; p[1] = (u8)(v >> 8); p[2] = (u8)(v >> 16); p[3] = (u8)(v >> 24); }
static void put16(u8* p, u32 v) { p[0] = (u8)v; p[1] = (u8)(v >> 8); }

static void fillInfo(void)
{
    put32(sInfo + RA_INFO_OFS_MAGIC, RA_INFO_MAGIC);
    put16(sInfo + RA_INFO_OFS_PROTOCOL, RA_STOCK_PROTOCOL_VERSION);
    put16(sInfo + RA_INFO_OFS_FEATURES, (rausb_params.romHashValid ? RA_INFO_FEATURE_HASH : 0) |
          RA_INFO_FEATURE_CHAINS | RA_INFO_FEATURE_SHORT_BLOCK | RA_INFO_FEATURE_STATS | RA_INFO_FEATURE_TX_WAIT |
          (rausb_params.cheatsOff ? RA_INFO_FEATURE_CHEATS_OFF : 0));
    put32(sInfo + RA_INFO_OFS_GAMECODE, rausb_params.gameCode);
    memcpy(sInfo + RA_INFO_OFS_HASH, rausb_params.romHash, 16);
    put32(sInfo + RA_INFO_OFS_STUB_VERSION, RA_STUB_VERSION);
    noteHotCode();
}

// Copies one watch entry with the widest accesses the alignment of both sides allows. Main RAM is a 16-bit bus
// for the arm7, so every byte access costs as much as a halfword one: a 4-byte value copied byte by byte takes
// 8 accesses, as halfwords 4.
INLINE void copyEntry(u8* out, const u8* src, u32 size)
{
    u32 align = (u32)out | (u32)src;
    if (size == 4 && (align & 3) == 0)
    {
        *(u32a*)out = *(const u32a*)src;
        return;
    }
    u32 b = 0;
    if ((align & 1) == 0)
    {
        if ((align & 3) == 0)
            for (; b + 4 <= size; b += 4)
                *(u32a*)(out + b) = *(const u32a*)(src + b);
        for (; b + 2 <= size; b += 2)
            *(u16a*)(out + b) = *(const u16a*)(src + b);
    }
    for (; b < size; b++)
        out[b] = src[b];
}

INLINE void zeroEntry(u8* out, u32 size)
{
    u32 b = 0;
    if (((u32)out & 1) == 0)
    {
        if (((u32)out & 3) == 0)
            for (; b + 4 <= size; b += 4)
                *(u32a*)(out + b) = 0;
        for (; b + 2 <= size; b += 2)
            *(u16a*)(out + b) = 0;
    }
    for (; b < size; b++)
        out[b] = 0;
}

// Copies the watched bytes of `count` decoded entries (adoptWatchList) to `out`; returns the payload length.
HOT static u32 buildPayload(u8* out, const u32* op, u32 count)
{
    u8* start = out;
    u32 base = 0;
    bool baseValid = false; // pointer chains (RA_WATCH_FLAG_*): starts invalid every frame
    for (; count > 0; count--, op += 2)
    {
        u32 sizeWord = op[1];
        u32 size = sizeWord & RA_WATCH_SIZE_MASK;
        const u8* src;
        if (!(sizeWord & RA_WATCH_FLAG_RELATIVE))
            src = (const u8*)op[0];
        else
            src = baseValid ? watchSource(base + op[0], size) : 0;
        if (src)
            copyEntry(out, src, size);
        else
            zeroEntry(out, size);
        if (sizeWord & RA_WATCH_FLAG_SET_BASE)
        {
            // read back from the payload, so base and sent value are the same snapshot
            baseValid = src && size == 4 && !(sizeWord & WATCH_OP_CLIPPED);
            if (!baseValid)
                base = 0;
            else if (((u32)out & 3) == 0)
                base = *(const u32a*)out;
            else
                base = out[0] | (out[1] << 8) | (out[2] << 16) | ((u32)out[3] << 24);
        }
        out += size;
    }
    return (u32)(out - start);
}

// The header goes in as words: sBlock is word aligned and the DS is little-endian like the wire.
_Static_assert(RA_FRAME_OFS_MAGIC == 0x00 && RA_FRAME_OFS_FRAME == 0x04 && RA_FRAME_OFS_SEQ == 0x08 &&
               RA_FRAME_OFS_LIST_VERSION == 0x0C && RA_FRAME_OFS_PAYLOAD_LEN == 0x0E &&
               RA_FRAME_OFS_SKIP_OWNER == 0x10 && RA_FRAME_OFS_SKIP_LOCK == 0x14 && RA_FRAME_OFS_SKIP_HOST == 0x18 &&
               RA_FRAME_OFS_GAMECODE == 0x1C && RA_FRAME_OFS_PAYLOAD == 0x20, "frame header layout");

static u32 sendFramePacket(void)
{
    // usbWrite sends sBlock without copying. No clearing: the header and the payload are all written,
    // and the transfer ends after them.
    u32 buildStart = timingNow();
    u32 payloadLength = buildPayload((u8*)sBlock + RA_FRAME_OFS_PAYLOAD, sWatch + RA_WATCH_OFS_ENTRIES / 4, sOpCount);

    sSeq++;
    sBlock[0] = RA_FRAME2_MAGIC;
    sBlock[1] = sVblanks;
    sBlock[2] = sSeq;
    sBlock[3] = sListVersion | (payloadLength << 16);
    sBlock[4] = sSkipOwner;
    sBlock[5] = sSkipLock;
    sBlock[6] = sSkipHost;
    sBlock[7] = rausb_params.gameCode;
    sStats.buildTicks += timingSince(buildStart);

    u32 sendStart = timingNow();
    sTxBusy = true;
    usbWrite(EP_IN, sBlock, RA_FRAME_HEADER_SIZE + payloadLength);
    sStats.sendTicks += timingSince(sendStart);
    return RA_FRAME_HEADER_SIZE + payloadLength;
}

static u32 linesSince(u16 startLine)
{
    int lines = (int)REG_VCOUNT - (int)startLine; // no division in the blob (no libgcc)
    if (lines < 0)
        lines += 263;
    return (u32)lines;
}

// Keeps polling events (the IRQ is still on) until the frame packet's transfer completes, at most sTxWait
// scanlines. Other events are handled as usual. If it doesn't finish, sTxBusy stays set and the next
// window carries on as before.
static void waitTxComplete(void)
{
    u16 startLine = REG_VCOUNT;
    u32 lines = 0;
    sStats.txWaits++;
    while (sTxBusy && (lines = linesSince(startLine)) < sTxWait)
    {
        u32 raw = usbGetEvent();
        sStats.ebReads++;
        if ((raw & ~EVENT_LAST_FLAG) == 0)
        {
            sStats.idleReads++;
            continue;
        }
        if (raw & EVENT_SETUP_RECEIVED)
            sSetups++;
        handleEvent(raw);
        sEvents++;
    }
    if (!sTxBusy)
        sStats.txWaitDone++;
    sStats.txWaitLines += lines;
}

// ---------------------------------------------------------------------------------------------
// Black box: a status record stored in the firmware's buffer of the unused endpoint 0x8F (E9 without
// starting a transfer). The cart stays powered over USB while the DS restarts, so the USB test ROM can
// read it back with EA after a hang and show how far the stub got.
// ---------------------------------------------------------------------------------------------

#define DEBUG_EP            0x8F
#define DEBUG_MAGIC         0x47424452 // "RDBG"
#define DEBUG_INTERVAL      60         // owned frames between records

static u32 sLastRaw[8]; // the last raw events, a ring: sLastRawPos is the newest
static u32 sLastRawPos;

static void writeDebugRecord(void)
{
    static u32 r[32]; // the rest of the 512-byte buffer is sent as zeros
    u32 start = timingNow();
    r[0] = DEBUG_MAGIC;
    r[1] = 1; // record version
    r[2] = (u32)&rausb_params;
    r[3] = sVblanks;
    r[4] = sSkipOwner;
    r[5] = sSkipLock;
    r[6] = sSkipHost;
    r[7] = sWindows;
    r[8] = sEvents;
    r[9] = sSetups;
    r[10] = sStage;
    r[11] = sConfigured | (sDtr << 8) | (sSuspended << 16) | (sTxBusy << 24);
    r[12] = sSeq;
    r[13] = sMaxWindowLines;
    r[14] = ++sDebugWrites;
    r[15] = rausb_params.gameCode;
    r[16] = rausb_params.cardLock;
    r[17] = sListVersion | (sListCount << 16);
    for (u32 i = 0; i < 8; i++)
        r[24 + i] = sLastRaw[(sLastRawPos + i) & 7]; // newest first
    r[27] = rausb_params.trampSkipsPtr ? *(const u32*)rausb_params.trampSkipsPtr : 0xFFFFFFFF; // shown as last[3]
    r[18] = rausb_params.mode;
    r[19] = sSkipSd;
    // 512 bytes into the endpoint buffer, no transfer
    cardWrite512(CMD_LO(0xE9, 0, DEBUG_EP, 0), cmdHi(512), r, 32, SETTINGS_WRITE_512 | latency());
    sStats.debugTicks += timingSince(start);
}

// ---------------------------------------------------------------------------------------------
// Per frame
// ---------------------------------------------------------------------------------------------

static void usbWindow(void)
{
    if (rausb_params.mode == RAUSB_MODE_NO_USB)
    {
        sStage = 9;
        if (++sOwnedFrames >= DEBUG_INTERVAL || sDebugWrites == 0)
        {
            sOwnedFrames = 0;
            writeDebugRecord();
        }
        return;
    }

    if (sDormant)
    {
        sSkipHost++;
        return;
    }

    if (!sStarted && (rausb_params.handoff & RAUSB_HANDOFF_VALID))
    {
        // Take over the Connect App's device (dspicora.nds): the controller kept running through Pico Launcher
        // and the loader (only a card reset stops it), enumerated, with the PC's port open. No E8 01, which the
        // stock firmware allows only ~3 times per cart power cycle.
        usbCommand(SUB_INTERRUPT_DISABLE, 0, 0, 0);
        resetDeviceState();
        u32 flags = rausb_params.handoff;
        sConfigured = (flags & RA_HANDOFF_FLAG_CONFIGURED) != 0;
        sDtr = (flags & RA_HANDOFF_FLAG_DTR) != 0;
        sRxArmed = sConfigured && (flags & RA_HANDOFF_FLAG_RX_ARMED) != 0;
        sTxBusy = sConfigured && (flags & RA_HANDOFF_FLAG_TX_BUSY) != 0;
        memcpy(sLineCoding, rausb_params.lineCoding, sizeof(sLineCoding));
        if (sConfigured && !sRxArmed)
            armRx();
        fillInfo();
        sAdopted = true;
        sStarted = true;
        sStage = 4; // took over
        writeDebugRecord();
        return;
    }

    if (!sStarted)
    {
        if (!countUsbInit())
        {
            // one more E8 01 would hang the firmware: the game runs as without the stub
            sDormant = true;
            sStage = 6; // USB init limit reached
            writeDebugRecord();
            return;
        }
        sStage = 1; // about to init
        writeDebugRecord();
        // Controller init (PLL start and reset) takes the firmware a while. We hold the card lock,
        // so the game can't send a card command the busy firmware would miss.
        usbCommand(SUB_CLEAR_EVENT_QUEUE, 0, 0, 0);
        usbCommand(SUB_INIT, 0, 0, 0);
        waitScanlines(40); // ~2.5 ms, once
        usbCommand(SUB_INTERRUPT_DISABLE, 0, 0, 0);
        resetDeviceState();
        fillInfo();
        sStarted = true;
        sStage = 2; // init done
        writeDebugRecord();
        return;
    }

    timingBegin();
    u32 windowStart = timingNow();
    u16 startLine = REG_VCOUNT;
    u8 wasConfigured = sConfigured, hadDtr = sDtr;
    usbCommand(SUB_INTERRUPT_ENABLE, 0, 0, 0);
    u32 pollStart = timingNow();
    u32 processed = 0, idle = 0;
    while (processed < rausb_params.maxEventsPerFrame && idle < sIdlePolls)
    {
        u32 raw = usbGetEvent();
        sStats.ebReads++;
        if ((raw & ~EVENT_LAST_FLAG) == 0)
        {
            idle++;
            sStats.idleReads++;
            continue;
        }
        idle = 0;
        sLastRawPos = (sLastRawPos - 1) & 7;
        sLastRaw[sLastRawPos] = raw;
        if (raw & EVENT_SETUP_RECEIVED)
            sSetups++;
        bool queueEmpty = handleEvent(raw);
        processed++;
        // Steady state is one event per frame (the previous frame packet went out), flagged as the last
        // one in the queue: stop there instead of paying for empty reads. An event that arrives later
        // stays queued for the next window, like one after the empty reads would. Not while enumerating,
        // where every extra round saves a frame.
        if (queueEmpty && sLastStop && sConfigured && sDtr)
        {
            sStats.lastStops++;
            break;
        }
    }
    sStats.pollTicks += timingSince(pollStart);
    sEvents += processed;
    sWindows++;

    // A live device with the companion attached completes the first frame packet within a frame or two. No
    // event at all for 10 s means the record was stale: the DS was restarted after the Connect App ran, which reset the
    // controller (card reset). Stop touching USB; the game runs as without the stub.
    if (sAdopted && sEvents == 0 && sWindows >= 600)
    {
        usbCommand(SUB_INTERRUPT_DISABLE, 0, 0, 0);
        sDormant = true;
        sStage = 5; // dormant
        writeDebugRecord();
        timingEnd(windowStart); // gives the borrowed timer back
        return;
    }

    // not gated on sSuspended: a transfer on a really suspended bus just doesn't complete (sTxBusy)
    if (sConfigured && sDtr && !sTxBusy)
    {
        if (sendFramePacket() > TX_PRELOAD_BYTES && sTxWait)
            waitTxComplete();
    }
    else
        sSkipHost++;

    usbCommand(SUB_INTERRUPT_DISABLE, 0, 0, 0);

    u32 lines = linesSince(startLine);
    if (lines > sMaxWindowLines)
        sMaxWindowLines = lines;
    sStage = 3; // running
    if (++sOwnedFrames >= sDebugInterval || wasConfigured != sConfigured || hadDtr != sDtr)
    {
        sOwnedFrames = 0;
        writeDebugRecord();
    }
    sStats.latency = latency();
    sStats.idlePolls = sIdlePolls;
    timingEnd(windowStart);
}

// status: 0 = slot-1 and the card lock are ours, 1 = slot-1 mapped to the arm9, 2 = lock busy,
// 3 = the loader's SD routine was interrupted (counted as a lock skip in the frame header)
void rausb_frame(u32 status)
{
    if (rausb_params.mode == RAUSB_MODE_RETURN)
        return;
    sVblanks++;
    if (status == 1)
    {
        sSkipOwner++;
        return;
    }
    if (status == 3)
        sSkipSd++;
    if (status != 0 || (REG_ROMCTRL & ROMCTRL_BUSY))
    {
        sSkipLock++;
        return;
    }

    u8 cardMode = REG_AUXSPICNT_HI;
    REG_AUXSPICNT_HI = 0x80; // ROM mode, no card transfer interrupt
    usbWindow();
    REG_AUXSPICNT_HI = cardMode;

    // Edges of the cartridge IRQ line inside the window were ours, the game must not see them.
    REG_IF = IRQ_CARD_LINE;
}
