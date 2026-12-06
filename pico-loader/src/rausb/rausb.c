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

// Hot path: the loops that run once per payload byte or bus word every frame (packet build, E9 feed), and the
// waits that spin on the card bus. They go into their own section, which the loader puts into the arm7 patch space
// (wram) when there is room. There the arm7 runs them without touching the main RAM bus, which it shares with the
// arm9: arm7 main RAM accesses during VBlank (code fetches above all) slow the arm9's own VBlank work, which shows
// as garbage lines on Pokemon SoulSilver's route changes, while the same time spent spinning in wram doesn't
// (2026-12-06). The loops are ARM code: wram is a 32-bit bus, so an ARM instruction costs no more to fetch than a
// Thumb one, and with 13 registers they keep their state in registers. HOT_THUMB is for the waits around them,
// where size counts more than speed. Callers reach hot functions as long calls (address in a register, bx): wram is
// out of BL range of main RAM, and a hot function calls back into the image only through a FAR_CALL function. The
// stub's stack (rausb_entry.s), its packet buffer (sBlock) and its statistics are there too.
#ifdef RAUSB_HOST_TEST
#define HOT __attribute__((noinline))
#define HOT_THUMB __attribute__((noinline))
#define HOT_DATA
#define FAR_CALL __attribute__((noinline))
#else
#define HOT __attribute__((section(".hot"), long_call, noinline, target("arm")))
#define HOT_THUMB __attribute__((section(".hot"), long_call, noinline, target("thumb")))
#define HOT_DATA __attribute__((section(".hot.data")))
#define FAR_CALL __attribute__((long_call, noinline))
#endif
#define INLINE static inline __attribute__((always_inline))

// Word and halfword views of byte buffers, for copies whose alignment was checked
typedef u16 __attribute__((may_alias)) u16a;
typedef u32 __attribute__((may_alias)) u32a;
#ifndef CHECK_ALIGNED
#define CHECK_ALIGNED(a, b, size) ((void)0) // the unit tests check accesses whose alignment was worked out ahead
#endif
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
#define RAUSB_TUNE_MAGIC    RA_TUNE_MAGIC // u32 magic, u32 key, u32 value (12 bytes, one short packet)

#define TUNE_LATENCY        1 // latencyClocks, 0x40..0x1FFF
#define TUNE_IDLE_POLLS     2 // empty EB reads that end the event loop, 1..8
#define TUNE_TIMING         3 // 1 = measure (resets the statistics), 0 = off
#define TUNE_RESET_STATS    4
#define TUNE_DEBUG_INTERVAL 5 // frames between black box records, 1..65535
#define TUNE_LAST_STOP      6 // 1 = an event with the firmware's "queue now empty" flag ends the loop
#define TUNE_TX_WAIT        7 // scanlines the window waits for one frame packet to go out, 0..32 (0 = off)
#define TUNE_WINDOW_LINES   8 // scanlines after which a window starts no further group packet, 0..64 (0 = group 0 only)
#define TUNE_RX_WAIT        9 // scanlines a window waits for the blocks of a list that is arriving, 0..64 (0 = off)
                              // key 10 is no longer used (ignored)
#define TUNE_KEYFRAME       RA_TUNE_KEY_KEYFRAME    // every group's next packet is full
#define TUNE_DELTA_CHECK    RA_TUNE_KEY_DELTA_CHECK // 1 = delta packets also carry the full payload (diagnostic)
#define TUNE_TX_STUCK       13 // windows a frame packet may stay unsent with the port open before the reconnect, 0 = never
#define TUNE_RECONNECT      14 // reconnect now (diagnostic, the value is ignored)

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
    u32 groupPackets;   // 0x64 frame packets of groups 1.. (after group 0 in a window; counted with timing off too)
    u32 windowStops;    // 0x68 windows that left groups unsent because their time was up (TUNE_WINDOW_LINES)
    u32 rxWaitLines;    // 0x6C sum of scanlines waited for the blocks of an arriving list
    u32 windowLines;    // 0x70 TUNE_WINDOW_LINES now
    u32 listBlocks;     // 0x74 RAW2 blocks received
    u32 lateSends;      // 0x78 group packets sent past TUNE_WINDOW_LINES because the window before dropped them as late
    u32 deltaPackets;   // 0x7C delta packets sent (counted with timing off too)
    u32 deltaWords;     // 0x80 changed words they carried
    u32 deltaGroups;    // 0x84 groups of the list in use with hashes for delta packets
    u32 reconnects;     // 0x88 soft reconnects for a frame packet the host never took (TUNE_TX_STUCK)
    u32 txBusyWindows;  // 0x8C windows in a row the frame packet in flight has been unsent with the port open
    u32 backlogRecords; // 0x90 VBlanks recorded into the backlog (counted with timing off too)
    u32 backlogPackets; // 0x94 RAF4 packets sent
    u32 recordTicks;    // 0x98 sum: recording skipped VBlanks (outside the window, timed when a timer is free)
    u32 recordMaxTicks; // 0x9C
    u32 recordsTimed;   // 0xA0
    u32 backlogWinTicks; // 0xA4 sum: whole windows that sent RAF4 packets
    u32 backlogWinMaxTicks; // 0xA8
    u32 backlogWins;    // 0xAC
} rausb_stats_t;        // 0xB0 bytes

// The firmware loads at most 2 USB packets (128 bytes) of a transfer at once, and refills only from its USB IRQ,
// which runs only between E8 11 and E8 12 (our window). A longer frame packet then took 2+ windows, so Beyblade's
// 305-byte packets reached the PC at 30/s. Waiting a few scanlines with the IRQ on lets the host take the rest.
#define TX_PRELOAD_BYTES    128
// The wait ends as soon as the transfer completes, so the limit only matters for packets that need it. Super Monkey
// Ball with the hot path in wram (2026-12-04): 304-byte packets 62% of frames at 4 lines (391 us per window), 94% at
// 5, 100% at 6 (688 us); 264-byte packets of 60 small entries 91% at 4 (637 us), 100% at 5 and 6 (780 us). Before
// the hot path the slower E9 kept the window open longer, and 4 lines reached 93-99% at 790-1260 us.
// A 508-byte packet (8 USB packets) needs more than the 6 lines that were enough for 304 bytes.
#define TX_WAIT_DEFAULT     10
// After group 0, further groups start only while the window is younger than this. Monkey Ball's horizon split
// missed when the window held the arm7 for ~1.5 ms (24 lines); one more group costs its wait (its build and E9
// overlap the packet before it). Pokemon SoulSilver, groups of 440 bytes after a 124-byte group 0 (2026-12-05):
// 10 lines -> 0.55 groups per window, 365 B per VBlank, window 0.94 ms; 12 -> 1 group, 561 B, 1.19 ms (before the
// two buffers 10 lines gave 1 group, 559 B, in 1.35 ms); 16 -> 1 group, 1.20 ms; 24 -> 2 groups, 1004 B, 1.78 ms.
#define WINDOW_LINES_DEFAULT 12
#define RX_WAIT_DEFAULT     6
// A frame packet the host doesn't take while the port is open: the host reads all the time, so a transfer still
// going after this many windows never ends (seen after the PC closed and reopened its port while one was going;
// nothing then came out until the cart was power-cycled). It can't be ended from here: a second transfer on a busy
// endpoint makes the firmware panic. The stub drops off the bus for RECONNECT_WINDOWS and comes back; the host then
// resets the bus and enumerates again, which resets the endpoints on both sides (no E8 01).
#define TX_STUCK_DEFAULT    120
#define RECONNECT_WINDOWS   30

static rausb_stats_t sStats HOT_DATA = { RAUSB_STATS_MAGIC, 0xFF, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x60, 2, 0, { 0, 0, 0, 0 },
                                0, 0, 0, TX_WAIT_DEFAULT, 0, 0, 0, 0, WINDOW_LINES_DEFAULT, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                                0, 0, 0, 0, 0, 0 };
static u8 sBacklogSent; // this window sent RAF4 packets (timingEnd)
static u32 sTxWait = TX_WAIT_DEFAULT; // TUNE_TX_WAIT
static u32 sWindowLines = WINDOW_LINES_DEFAULT; // TUNE_WINDOW_LINES
static u32 sRxWait = RX_WAIT_DEFAULT; // TUNE_RX_WAIT
static u8 sTiming;              // TUNE_TIMING
static u8 sLastStop = 1;        // TUNE_LAST_STOP
static u32 sIdlePolls = 2;      // TUNE_IDLE_POLLS
static u32 sDebugInterval = 60; // TUNE_DEBUG_INTERVAL
static u32 sTxStuck = TX_STUCK_DEFAULT; // TUNE_TX_STUCK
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

// Gives the borrowed timer back: stopped again, other bits as the game left them.
static void timingRelease(void)
{
    TM_CNT_H(sTimer) = sTimerSavedCnt;
    sTimer = -1;
}

static void timingEnd(u32 windowStart)
{
    sStats.timer = sTimer < 0 ? 0xFF : (u32)sTimer;
    bool backlogSent = sBacklogSent;
    sBacklogSent = false;
    if (sTimer < 0)
        return;
    u32 ticks = timingSince(windowStart);
    timingRelease();
    if (backlogSent)
    {
        sStats.backlogWins++;
        sStats.backlogWinTicks += ticks;
        if (ticks > sStats.backlogWinMaxTicks)
            sStats.backlogWinMaxTicks = ticks;
    }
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
    u32 tunes = sStats.tunes, deltaGroups = sStats.deltaGroups, reconnects = sStats.reconnects;
    memset(&sStats, 0, sizeof(sStats));
    sStats.magic = RAUSB_STATS_MAGIC;
    sStats.timer = 0xFF;
    sStats.tunes = tunes;
    sStats.deltaGroups = deltaGroups;
    sStats.reconnects = reconnects;
    sStats.txWaitLimit = sTxWait;
    sStats.windowLines = sWindowLines;
    noteHotCode();
}

static void fillInfo2(void);
static void invalidateHashes(void);
static u8 sReconnectAsked; // TUNE_RECONNECT: the window drops off the bus where a stuck packet would
static u8 sDeltaCheck; // TUNE_DELTA_CHECK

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
            if (value > 32)
                return;
            sTxWait = value;
            sStats.txWaitLimit = value;
            fillInfo2();
            break;
        case TUNE_WINDOW_LINES:
            if (value > 64)
                return;
            sWindowLines = value;
            sStats.windowLines = value;
            fillInfo2();
            break;
        case TUNE_RX_WAIT:
            if (value > 64)
                return;
            sRxWait = value;
            break;
        case TUNE_KEYFRAME:
            invalidateHashes();
            break;
        case TUNE_DELTA_CHECK:
            sDeltaCheck = value != 0;
            invalidateHashes();
            break;
        case TUNE_TX_STUCK:
            if (value > 0xFFFF)
                return;
            sTxStuck = value;
            break;
        case TUNE_RECONNECT:
            sReconnectAsked = true;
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

HOT static void cardNone(u32 cmdLo, u32 cmdHigh)
{
    cardStart(cmdLo, cmdHigh, SETTINGS_NONE);
    while (REG_ROMCTRL & ROMCTRL_BUSY)
        ;
}

HOT static u32 cardRead4(u32 cmdLo, u32 cmdHigh, u32 settings)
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

HOT static void cardRead512(u32 cmdLo, u32 cmdHigh, u32* dst, u32 settings)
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
// so this loop sets the pace: ~0.6 us per word is the bus itself at this clock, the rest is CPU time. The next
// word is loaded (main RAM) while the bus clocks out the current one, not after the bus asks for it.
HOT static void cardWrite512(u32 cmdLo, u32 cmdHigh, const u32* src, u32 words, u32 settings)
{
    if (words > 128)
        words = 128;
    u32 zeros = 128 - words;
    u32 next = words ? *src++ : 0;
    cardStart(cmdLo, cmdHigh, settings);
    while (words)
    {
        u32 ctrl = REG_ROMCTRL;
        if (ctrl & ROMCTRL_DATA_READY)
        {
            REG_CARD_DATA = next;
            if (--words)
                next = *src++;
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
#define SUB_CONNECT             0x04 // pull-up on (E8 01 turns it on too)
#define SUB_DISCONNECT          0x05 // pull-up off: the host sees the device leave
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

// 512 byte card transfer block, also where frame packets are built. A packet that may become a delta builds its
// payload behind room for the mask (RA_DELTA_MASK_SIZE), so a full group's payload runs 16 bytes past the block.
static u32 sBlock[128 + RA_DELTA_MASK_SIZE / 4] HOT_DATA;

// The watch list: a RAW1 block or the blocks of a RAW2 list, decoded (decodeList). Its size is what the loader
// reserves from the game's arm7 arena beyond the code, so keep it modest. 10 blocks: a list packed so each achievement
// reads one group repeats shared reads in every group (Pokemon SoulSilver in hardcore needs ~510 entries).
#define RAUSB_LIST_BLOCKS   10
#define RAUSB_MAX_ENTRIES   (RAUSB_LIST_BLOCKS * RA_WATCH2_BLOCK_ENTRIES) // 620
#define RAUSB_MAX_GROUPS    128
_Static_assert(RAUSB_LIST_BLOCKS <= 32, "the loaded-blocks mask is a u32");
_Static_assert(RAUSB_MAX_GROUPS <= 255, "RAF3 sends the group count as a u8");
static u32 sOps[RAUSB_MAX_ENTRIES * 2];
static u16 sGroupStart[RAUSB_MAX_GROUPS + 1]; // first entry of each group; the entry count behind the last one
static u16 sOpCount;            // entries in the adopted list
static u8 sGroupCount;          // groups in it (0 = no list)
static u8 sNextGroup;           // the group after group 0 whose turn it is
static bool sDroppedLate;       // the last group packet built was dropped because the window's time was up
static u32 sFrameMagic = RA_FRAME2_MAGIC; // RAF2 for RAW1 lists (older PCs), RAF3 for RAW2
static u32 sListGeneration;     // changes whenever the list in use does
// a RAW2 list that is arriving (sLoadingVersion 0 = none)
static u16 sLoadingVersion, sLoadingTotal;
static u8 sLoadingBlocks, sLoadedBlocks;
static u32 sLoadedMask;

// Delta packets (ra_protocol.h RA_FRAME3_GROUP_DELTA). For each group over RA_DELTA_MIN_PAYLOAD bytes, in group order
// while the store lasts, the stub keeps a hash of every chunk of RAUSB_CHUNK_WORDS payload words as last sent, not
// the bytes: a copy of every group doesn't fit the game (Pokemon SoulSilver's list needs ~5.3 KB; 8 KB more of its
// arm7 main arena froze it after 28 s, and its arm7 wram arena is the arm7's SDK heap: taking 8 KB of it froze the
// game at boot). A chunk whose hash changed goes out whole. Each hash step is a bijection of the hash for a given
// word, so a chunk with one changed word always gets a new hash; with more changed words two hashes match by chance
// about once in 2^32, and the full packet every RAUSB_DELTA_FULL_EVERY packets puts that right.
#define RAUSB_DELTA_FULL_EVERY 64 // every this many packets of a group one is full, whatever the PC got before
#define RAUSB_CHUNK_WORDS   8
#define RAUSB_HASH_BYTES    1024 // 256 chunks: 17 groups of 480 bytes (SoulSilver's list has 16)
#define RAUSB_HASH_SEED     0x6A09E667u
#define RAUSB_HASH_MUL      0x9E3779B1u // odd: multiplying by it is a bijection
_Static_assert(RAUSB_MAX_GROUPS <= RA_FRAME3_GROUP_MASK + 1, "the group byte keeps bit 7 for RA_FRAME3_GROUP_DELTA");
_Static_assert(RA_DELTA_MASK_SIZE * 8 >= RA_FRAME_PAYLOAD_MAX / 4, "one mask bit per payload word");
_Static_assert(32 % RAUSB_CHUNK_WORDS == 0, "a chunk's mask bits lie in one mask word");
static u32 sHashes[RAUSB_HASH_BYTES / 4];
static u16 sHashAt[RAUSB_MAX_GROUPS];   // index + 1 of each group's first chunk hash in sHashes, 0 = none
static u32 sHashValid[RAUSB_MAX_GROUPS / 32]; // bit per group: its hashes are of what the PC has
static u8 sFullIn[RAUSB_MAX_GROUPS];    // delta packets of the group until the next full one
static u8 sDeltaOn;                     // the list in use asked for delta packets (RA_WATCH2_FLAG_DELTA)

// Backlog (ra_protocol.h RA_FRAME4_MAGIC): group 0 of every VBlank the stub can't send, queued as records until a window
// can. The queue is a run of whole records from sBacklogStart to sBacklogEnd (word indexes); a window takes records from
// the front, recording appends at the back and moves what is left to the front when the end has no room. In the
// main-RAM reservation like the list: Pokemon SoulSilver ran with ~16 KB reserved and froze with ~23 KB, so the queue
// is kept small. A load in Super Monkey Ball skipped at most 15 VBlanks in a row with windows in between (2026-12-06),
// and a quiet VBlank costs a record of 24 bytes (header and mask), so 1.5 KB is plenty there.
// Records after the first are deltas against the record before (chunk hashes like delta packets, of their own).
#define RAUSB_BACKLOG_BYTES 1536
#define RAUSB_BACKLOG_WORDS (RAUSB_BACKLOG_BYTES / 4)
#define BACKLOG_CHUNKS      ((RA_FRAME_PAYLOAD_MAX / 4 + RAUSB_CHUNK_WORDS - 1) / RAUSB_CHUNK_WORDS)
_Static_assert(RA_BACKLOG_REC_HEADER_SIZE == 8, "a record header is two words");
_Static_assert(RAUSB_BACKLOG_WORDS >= 2 * (2 + RA_DELTA_MASK_SIZE / 4 + RA_BACKLOG_GROUP0_MAX / 4),
               "room for two records of the biggest group 0 while one is built");
static u32 sBacklog[RAUSB_BACKLOG_WORDS];
static u16 sBacklogStart, sBacklogEnd;
static u32 sBacklogHashes[BACKLOG_CHUNKS];  // of the last record's payload
static u8 sBacklogHashValid;                // the next record may be a delta
static u8 sBacklogWanted;                   // the list in use asked for the backlog (RA_WATCH2_FLAG_BACKLOG)
static u16 sGroup0Bytes;                    // group 0's payload length (decodeList)
static u32 sBacklogDropped;                 // VBlanks not recorded: the queue was full

static void clearBacklog(void)
{
    sBacklogStart = 0;
    sBacklogEnd = 0;
    sBacklogHashValid = false;
}

static void invalidateHashes(void)
{
    for (u32 i = 0; i < RAUSB_MAX_GROUPS / 32; i++)
        sHashValid[i] = 0;
    sBacklogHashValid = false;
}

static u32 latency(void)
{
    return rausb_params.latencyClocks & 0x1FFF;
}

static void usbCommand(u8 sub, u8 b2, u8 b3, u32 tail)
{
    cardNone(CMD_LO(0xE8, sub, b2, b3), cmdHi(tail));
}

HOT_THUMB static u32 usbGetEvent(void)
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
static u16 sListVersion;

static void resetDeviceState(void)
{
    sConfigured = false;
    sDtr = false;
    sCtrlStage = CTRL_IDLE;
    sAddressPending = false;
    sTxBusy = false;
    sRxArmed = false;
    invalidateHashes(); // a packet in flight may never have reached the PC
    clearBacklog();     // the next port's PC wasn't there for these VBlanks
}

static u32 sReconnectIn;    // windows until the pull-up goes on again, 0 = on the bus
static u32 sTxBusyWindows;  // windows in a row the frame packet in flight has been unsent with the port open

// Drops off the bus; usbWindow comes back RECONNECT_WINDOWS later. The host then resets the bus and enumerates the
// device again (the endpoints start over on both sides) and the PC's port reopens. The watch list stays.
static void softReconnect(void)
{
    usbCommand(SUB_DISCONNECT, 0, 0, 0);
    resetDeviceState();
    sReconnectIn = RECONNECT_WINDOWS;
    sReconnectAsked = false;
    sTxBusyWindows = 0;
    sStats.reconnects++;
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
            if (sDtr != ((sWValue & 1) != 0))
            {
                invalidateHashes(); // a port opened again starts without the groups the last one got
                clearBacklog();
            }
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

// Info blocks at RA_INFO_VADDR (protocol version, features, the game hash) and RA_INFO2_VADDR (what a RAW2 list
// may hold), so the PC can identify the game and size its list with an ordinary watch list. Filled in at USB init.
static u8 sInfo[RA_INFO_SIZE + RA_INFO2_SIZE] __attribute__((aligned(4)));

// Where the bytes of a watch entry come from: main RAM, or one of the stub's virtual blocks. 0 = invalid.
INLINE const u8* watchSource(u32 address, u32 size)
{
    if (address >= RA_WATCH_ADDR_MIN && address < RA_WATCH_ADDR_END && size <= RA_WATCH_ADDR_END - address)
        return (const u8*)address;
    if (address - RAUSB_STATS_VADDR <= sizeof(sStats) && size <= sizeof(sStats) - (address - RAUSB_STATS_VADDR))
        return (const u8*)&sStats + (address - RAUSB_STATS_VADDR);
    if (address - RA_INFO_VADDR <= sizeof(sInfo) && size <= sizeof(sInfo) - (address - RA_INFO_VADDR))
        return sInfo + (address - RA_INFO_VADDR);
    return 0;
}

// The adopted list, decoded once so the per-frame copy does little per entry (it runs from main RAM with the
// arm7 held, ~20 us per entry before; a window of ~1.5-2 ms shifted Super Monkey Ball's horizon split by a line).
// Each entry is two words in place of the wire entry: an absolute entry's address becomes its source pointer
// (0 = sent as zeros); a relative entry keeps its offset. Group flags become sGroupStart. Each group's sizes are
// clipped to the payload limit here; entries past it keep a size of 0. An ADD_INDEX entry keeps its scale and
// becomes size 0 whatever the wire said (it reads nothing).
// Most entries are plain values of 1, 2 or 4 bytes. Where each lands in the payload is fixed by the sizes before
// it, so whether it can be copied with one load and one store is known here: such an entry keeps just its size
// (0..4) as its size word, and buildPayload copies it without looking at flags or alignment. Every other absolute
// entry gets WATCH_OP_SLOW (an invalid source, a size of 3 or over 4, an odd address for its size, a cut).
#define WATCH_OP_CLIPPED    0x10000000u // internal: the size was cut at RA_FRAME_PAYLOAD_MAX
#define WATCH_OP_SLOW       0x02000000u // internal: an absolute entry that needs the general copy
#define WATCH_OP_FAST_MAX   4           // size words up to this are fast entries
#define WATCH_OP_RARE       (RA_WATCH_FLAG_SET_BASE | RA_WATCH_FLAG_KEEP_INDEX | RA_WATCH_FLAG_ADD_INDEX)

// A valid source and payload offset (from the payload's start, which is word aligned) a single access can copy.
INLINE bool isFastCopy(u32 source, u32 offset, u32 size)
{
    u32 align = source | offset;
    if (size == 0 || size == 1)
        return true;
    if (size == 2)
        return (align & 1) == 0;
    if (size == 4)
        return (align & 3) == 0;
    return false;
}

// Chunk hashes for delta packets for a group of `bytes` payload bytes, if it is over RA_DELTA_MIN_PAYLOAD and the store
// has room; `used` counts the hashes given out.
static void assignHashes(u32 group, u32 bytes, u32* used)
{
    u32 chunks = (bytes + RAUSB_CHUNK_WORDS * 4 - 1) / (RAUSB_CHUNK_WORDS * 4);
    sHashAt[group] = 0;
    sFullIn[group] = 0;
    if (sDeltaOn && bytes > RA_DELTA_MIN_PAYLOAD && *used + chunks <= RAUSB_HASH_BYTES / 4)
    {
        sHashAt[group] = (u16)(*used + 1);
        *used += chunks;
        sStats.deltaGroups++;
    }
}

// Set sDeltaOn first: it decides which groups get hashes for delta packets.
static void decodeList(u32 count)
{
    u32 groups = 0;
    u32 left = RA_FRAME_PAYLOAD_MAX;
    u32 hashesUsed = 0;
    u32* op = sOps;
    sGroupStart[0] = 0;
    sStats.deltaGroups = 0;
    for (u32 n = 0; n < count; n++, op += 2)
    {
        u32 sizeWord = op[1];
        // a list with more groups than the stub has keeps adding to its last one (and gets cut at its limit)
        if ((sizeWord & RA_WATCH_FLAG_GROUP) && groups + 1 < RAUSB_MAX_GROUPS)
        {
            if (groups == 0)
                sGroup0Bytes = (u16)(RA_FRAME_PAYLOAD_MAX - left);
            assignHashes(groups, RA_FRAME_PAYLOAD_MAX - left, &hashesUsed);
            sGroupStart[++groups] = (u16)n;
            left = RA_FRAME_PAYLOAD_MAX;
        }
        if (sizeWord & RA_WATCH_FLAG_ADD_INDEX)
        {
            op[1] = RA_WATCH_FLAG_ADD_INDEX;
            continue;
        }
        u32 size = sizeWord & RA_WATCH_SIZE_MASK;
        u32 flags = sizeWord & (RA_WATCH_FLAG_SET_BASE | RA_WATCH_FLAG_RELATIVE | RA_WATCH_FLAG_KEEP_INDEX);
        if (flags & RA_WATCH_FLAG_SET_BASE)
            flags |= sizeWord & RA_WATCH_BASE_BITS_MASK;
        u32 offset = RA_FRAME_PAYLOAD_MAX - left;
        if (size > left)
        {
            size = left;
            flags |= WATCH_OP_CLIPPED;
        }
        left -= size;
        if (!(flags & RA_WATCH_FLAG_RELATIVE))
        {
            u32 source = (u32)watchSource(op[0], size);
            op[0] = source;
            if (flags || !source || !isFastCopy(source, offset, size))
                flags |= WATCH_OP_SLOW;
        }
        op[1] = flags | size;
    }
    if (groups == 0)
        sGroup0Bytes = (u16)(RA_FRAME_PAYLOAD_MAX - left);
    assignHashes(groups, RA_FRAME_PAYLOAD_MAX - left, &hashesUsed);
    invalidateHashes();
    clearBacklog();
    sGroupStart[groups + 1] = (u16)count;
    sGroupCount = (u8)(groups + 1);
    sOpCount = (u16)count;
    sNextGroup = 1;
    sListGeneration++;
}

INLINE u32 get16(const u8* p) { return p[0] | (p[1] << 8); }

// A RAW1 block in sBlock: one block, no groups, answered with RAF2 packets (what PCs before RAW2 expect).
static void adoptWatchList(u32 length)
{
    const u8* block = (const u8*)sBlock;
    u32 count = get16(block + RA_WATCH_OFS_COUNT);
    u32 inBlock = 0;
    for (u32 end = RA_WATCH_OFS_ENTRIES + RA_WATCH_ENTRY_SIZE; end <= length; end += RA_WATCH_ENTRY_SIZE)
        inBlock++; // (length - 8) / 8 without a division (no libgcc in the blob)
    if (count > inBlock)
        count = inBlock;
    if (count > RA_WATCH_MAX_ENTRIES)
        count = RA_WATCH_MAX_ENTRIES;
    // Entries start at a word boundary (RA_WATCH_OFS_ENTRIES), and the DS is little-endian like the wire.
    const u32* entries = sBlock + RA_WATCH_OFS_ENTRIES / 4;
    for (u32 i = 0; i < 2 * count; i += 2)
    {
        sOps[i] = entries[i];
        sOps[i + 1] = entries[i + 1] & ~RA_WATCH_FLAG_GROUP;
    }
    sLoadingVersion = 0;
    sDeltaOn = false;
    sBacklogWanted = false;
    decodeList(count);
    sListVersion = (u16)get16(block + RA_WATCH_OFS_VERSION);
    sFrameMagic = RA_FRAME2_MAGIC;
}

// One block of a RAW2 list in sBlock. The list in use is overwritten from the first block of a new list on, so it
// stops there: until every block has arrived, packets carry no payload and list version 0.
static void receiveListBlock(u32 length)
{
    const u8* block = (const u8*)sBlock;
    u32 version = get16(block + RA_WATCH2_OFS_VERSION);
    u32 count = get16(block + RA_WATCH2_OFS_COUNT);
    u32 index = block[RA_WATCH2_OFS_BLOCK];
    u32 blocks = block[RA_WATCH2_OFS_BLOCKS];
    u32 total = get16(block + RA_WATCH2_OFS_TOTAL);
    u32 first = (index << 6) - (index << 1); // index * RA_WATCH2_BLOCK_ENTRIES (62), no division or multiply call
    _Static_assert(RA_WATCH2_BLOCK_ENTRIES == 62, "first entry of a block");
    if (version == 0 || index >= blocks || blocks > RAUSB_LIST_BLOCKS || total > RAUSB_MAX_ENTRIES ||
        count > RA_WATCH2_BLOCK_ENTRIES || first + count > total || length < RA_WATCH2_OFS_ENTRIES + (count << 3))
        return;
    if (index + 1 < blocks ? count != RA_WATCH2_BLOCK_ENTRIES : first + count != total)
        return;
    sStats.listBlocks++;
    if (version != sLoadingVersion || blocks != sLoadingBlocks || total != sLoadingTotal)
    {
        sLoadingVersion = (u16)version;
        sLoadingBlocks = (u8)blocks;
        sLoadingTotal = (u16)total;
        sLoadedBlocks = 0;
        sLoadedMask = 0;
        sGroupCount = 0;
        sOpCount = 0;
        sListVersion = 0;
        sFrameMagic = RA_FRAME3_MAGIC;
        sListGeneration++;
        clearBacklog();
    }
    const u32* entries = sBlock + RA_WATCH2_OFS_ENTRIES / 4;
    u32* op = sOps + 2 * first;
    for (u32 i = 0; i < 2 * count; i++)
        op[i] = entries[i];
    if (!(sLoadedMask & (1u << index)))
    {
        sLoadedMask |= 1u << index;
        sLoadedBlocks++;
    }
    if (sLoadedBlocks == blocks)
    {
        // every block carries the list's flags; the last one decides
        sDeltaOn = (sBlock[RA_WATCH2_OFS_FLAGS / 4] & RA_WATCH2_FLAG_DELTA) != 0;
        sBacklogWanted = (sBlock[RA_WATCH2_OFS_FLAGS / 4] & RA_WATCH2_FLAG_BACKLOG) != 0;
        decodeList(total);
        sListVersion = (u16)version;
        sLoadingVersion = 0;
        sLoadingBlocks = 0;
        sLoadedBlocks = 0;
    }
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
                else if (sBlock[0] == RA_WATCH2_MAGIC && length >= RA_WATCH2_OFS_ENTRIES)
                    receiveListBlock(length);
                else if (sBlock[0] == RA_WATCH_MAGIC)
                    adoptWatchList(length);
            }
            if (sConfigured)
                armRx();
            break;
    }
}

// Returns the firmware's "queue is empty now" flag of the last word read (bit 31). A setup event is
// two words, and only the second one can carry it.
FAR_CALL static bool handleEvent(u32 raw)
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
          RA_INFO_FEATURE_LONG_LISTS | RA_INFO_FEATURE_INDEX | RA_INFO_FEATURE_DELTA | RA_INFO_FEATURE_MASKED_BASE |
          RA_INFO_FEATURE_BACKLOG | (rausb_params.cheatsOff ? RA_INFO_FEATURE_CHEATS_OFF : 0));
    put32(sInfo + RA_INFO_OFS_GAMECODE, rausb_params.gameCode);
    memcpy(sInfo + RA_INFO_OFS_HASH, rausb_params.romHash, 16);
    put32(sInfo + RA_INFO_OFS_STUB_VERSION, RA_STUB_VERSION);
    fillInfo2();
    noteHotCode();
}

// also after a tune block changed the window's limits
static void fillInfo2(void)
{
    u8* info2 = sInfo + RA_INFO_SIZE;
    put16(info2 + RA_INFO2_OFS_MAX_ENTRIES, RAUSB_MAX_ENTRIES);
    put16(info2 + RA_INFO2_OFS_MAX_GROUPS, RAUSB_MAX_GROUPS);
    put16(info2 + RA_INFO2_OFS_GROUP_PAYLOAD, RA_FRAME_PAYLOAD_MAX);
    put16(info2 + RA_INFO2_OFS_WINDOW_LINES, sWindowLines);
    put16(info2 + RA_INFO2_OFS_TX_WAIT, sTxWait);
    put16(info2 + RA_INFO2_OFS_DELTA_BYTES, RAUSB_HASH_BYTES);
    put16(info2 + RA_INFO2_OFS_BACKLOG_BYTES, RAUSB_BACKLOG_BYTES);
}

// Word loops for the payload (main RAM): the arm7 pays a full access per ldr/str there but much less per word of an
// ldm/stm burst, and GCC doesn't emit those for these loops (16-byte bursts in C cost buildPayload two stack spills).
// copyWords copies forwards, so it may move words to a lower address over themselves. copyShifted puts each output
// word together from two source words, for a source at another offset within its word than the output (the arm7 can't
// load an unaligned word): dst[i] = src[i] >> shift | src[i + 1] << (32 - shift), shift 8, 16 or 24; it reads count + 1
// words. On the DS both are rausb_hot.s; these C versions are what the host tests run, and what the assembly is checked
// against.
#ifndef RAUSB_HOST_TEST
void rausbCopyWords(u32* dst, const u32* src, u32 count) __attribute__((long_call));
void rausbCopyShifted(u32* dst, const u32* src, u32 count, u32 shift) __attribute__((long_call));
#define copyWords rausbCopyWords
#define copyShifted rausbCopyShifted
#else
HOT static void copyWords(u32* dst, const u32* src, u32 count)
{
    for (; count--; dst++, src++)
    {
        CHECK_ALIGNED(dst, src, 4);
        *dst = *src;
    }
}

HOT static void copyShifted(u32* dst, const u32* src, u32 count, u32 shift)
{
    CHECK_ALIGNED(dst, src, 4);
    u32 low = *src++;
    for (; count--; dst++)
    {
        u32 high = *src++;
        *dst = (low >> shift) | (high << (32 - shift));
        low = high;
    }
}
#endif

// A value of 0-4 bytes, read and written with the widest accesses each side's alignment allows. Main RAM is a 16-bit
// bus for the arm7, so a byte access costs as much as a halfword one and a word two: a 4-byte value at an odd address
// takes three accesses (byte, halfword, byte), not four. Pointer chains (Pokemon SoulSilver reads nothing else) put most
// values at odd payload offsets. The value passes through a register, so a base or an index is the value just sent.
INLINE u32 loadValue(const u8* src, u32 size)
{
    u32 odd = (u32)src & 1;
    if (size == 4)
    {
        if (((u32)src & 3) == 0)
        {
            CHECK_ALIGNED(src, src, 4);
            return *(const u32a*)src;
        }
        if (!odd)
        {
            CHECK_ALIGNED(src, src + 2, 2);
            return *(const u16a*)src | ((u32)*(const u16a*)(src + 2) << 16);
        }
        CHECK_ALIGNED(src + 1, src + 1, 2);
        return src[0] | ((u32)*(const u16a*)(src + 1) << 8) | ((u32)src[3] << 24);
    }
    if (size == 2)
    {
        if (!odd)
        {
            CHECK_ALIGNED(src, src, 2);
            return *(const u16a*)src;
        }
        return src[0] | (src[1] << 8);
    }
    if (size == 1)
        return src[0];
    if (size == 3) // rare: bytes (less hot path code)
        return src[0] | (src[1] << 8) | (src[2] << 16);
    return 0;
}

INLINE void storeValue(u8* out, u32 size, u32 value)
{
    u32 odd = (u32)out & 1;
    if (size == 4)
    {
        if (((u32)out & 3) == 0)
        {
            CHECK_ALIGNED(out, out, 4);
            *(u32a*)out = value;
        }
        else if (!odd)
        {
            CHECK_ALIGNED(out, out + 2, 2);
            *(u16a*)out = (u16)value;
            *(u16a*)(out + 2) = (u16)(value >> 16);
        }
        else
        {
            CHECK_ALIGNED(out + 1, out + 1, 2);
            out[0] = (u8)value;
            *(u16a*)(out + 1) = (u16)(value >> 8);
            out[3] = (u8)(value >> 24);
        }
    }
    else if (size == 2)
    {
        if (!odd)
        {
            CHECK_ALIGNED(out, out, 2);
            *(u16a*)out = (u16)value;
        }
        else
        {
            out[0] = (u8)value;
            out[1] = (u8)(value >> 8);
        }
    }
    else if (size == 1)
        out[0] = (u8)value;
    else if (size == 3)
    {
        out[0] = (u8)value;
        out[1] = (u8)(value >> 8);
        out[2] = (u8)(value >> 16);
    }
}

// Copies a watch entry of more than 4 bytes: up to 3 bytes to the first word address of `out`, the whole words as
// bursts (copyWords where the source is then word aligned too, else copyShifted, whose first and last loads may reach
// up to 3 bytes outside the entry, always inside the words that hold its first and last byte), then up to 3 more.
// (Byte loops for those few bytes: the value helpers inlined twice more cost the hot path ~0.5 KB of wram.)
INLINE void copyEntry(u8* out, const u8* src, u32 size)
{
    for (; (u32)out & 3; size--)
        *out++ = *src++;
    u32 words = size >> 2;
    if (words)
    {
        u32 shift = ((u32)src & 3) * 8;
        if (shift == 0)
            copyWords((u32*)out, (const u32*)src, words);
        else
            copyShifted((u32*)out, (const u32*)((u32)src & ~3u), words, shift);
        out += words << 2;
        src += words << 2;
    }
    for (size &= 3; size; size--)
        *out++ = *src++;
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
    u32 index = 0;
    bool indexValid = false; // indexed pointers: the same
    for (; count > 0; count--, op += 2)
    {
        u32 address = op[0];
        u32 sizeWord = op[1];
        if (sizeWord <= WATCH_OP_FAST_MAX)
        {
            // absolute, valid, aligned for its size (decodeList): sizes 0, 1, 2, 4
            if (sizeWord == 4)
            {
                CHECK_ALIGNED(out, (const void*)address, 4);
                *(u32a*)out = *(const u32a*)address;
            }
            else if (sizeWord == 2)
            {
                CHECK_ALIGNED(out, (const void*)address, 2);
                *(u16a*)out = *(const u16a*)address;
            }
            else if (sizeWord == 1)
                *out = *(const u8*)address;
            out += sizeWord;
            continue;
        }
        if (sizeWord & RA_WATCH_FLAG_ADD_INDEX)
        {
            baseValid = baseValid && indexValid;
            base = baseValid ? base + index * address : 0;
            continue;
        }
        u32 size = sizeWord & RA_WATCH_SIZE_MASK;
        const u8* src;
        if (!(sizeWord & RA_WATCH_FLAG_RELATIVE))
            src = (const u8*)address;
        else
            src = baseValid ? watchSource(base + address, size) : 0;
        u32 value = 0; // a base or an index is 1, 2 or 4 bytes: what a longer entry sets is invalid anyway
        if (size <= 4)
        {
            // the value goes through a register: a base or an index is the value sent, read once
            if (src)
                value = loadValue(src, size);
            storeValue(out, size, value);
        }
        else if (src)
            copyEntry(out, src, size);
        else
            zeroEntry(out, size);
        if (sizeWord & WATCH_OP_RARE)
        {
            bool valid = src && !(sizeWord & WATCH_OP_CLIPPED);
            if (sizeWord & RA_WATCH_FLAG_SET_BASE)
            {
                baseValid = valid && size == 4;
                base = baseValid ? value : 0;
                // masked: the DS address of the RA address (value & mask), as an emulator reads it
                u32 bits = (sizeWord & RA_WATCH_BASE_BITS_MASK) >> RA_WATCH_BASE_BITS_SHIFT;
                if (baseValid && bits != 0)
                    base = RA_WATCH_ADDR_MIN + (bits >= 32 ? value : value & (0xFFFFFFFFu >> (32 - bits)));
            }
            if (sizeWord & RA_WATCH_FLAG_KEEP_INDEX)
            {
                indexValid = valid && (size == 1 || size == 2 || size == 4);
                index = indexValid ? value : 0;
            }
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

_Static_assert(RA_FRAME3_OFS_GROUP == 0x10 && RA_FRAME3_OFS_GROUPS == 0x11 && RA_FRAME3_OFS_SKIP_OWNER == 0x12 &&
               RA_FRAME3_OFS_SKIP_LOCK == 0x14 && RA_FRAME3_OFS_SKIP_HOST == 0x16 && RA_FRAME3_OFS_LOADING == 0x18 &&
               RA_FRAME3_OFS_LOADED == 0x1A && RA_FRAME3_OFS_LOAD_BLOCKS == 0x1B, "RAF3 header layout");

// Hashes a group's new payload (`count` words at `words`, count <= 128) chunk by chunk (RAUSB_CHUNK_WORDS words, the
// last one shorter) and stores each chunk's hash in `hashes`. With a `mask`, also writes the mask of the words of the
// chunks whose hash changed (RA_DELTA_MASK_SIZE bytes, unused bits zero). Returns how many words those chunks hold.
// Per word: h = (ror(h, 17) ^ word) * RAUSB_HASH_MUL, from RAUSB_HASH_SEED for each chunk.
// On the DS it is rausb_hot.s like copyWords (see there); this C version is what the host tests run.
#ifndef RAUSB_HOST_TEST
u32 rausbHashChunks(u32* mask, const u32* words, u32* hashes, u32 count) __attribute__((long_call));
#define hashChunks rausbHashChunks
#else
HOT static u32 hashChunks(u32* mask, const u32* words, u32* hashes, u32 count)
{
    u32 changed = 0, bits = 0, m = 0;
    for (u32 i = 0, c = 0; i < count; c++)
    {
        u32 n = count - i < RAUSB_CHUNK_WORDS ? count - i : RAUSB_CHUNK_WORDS;
        u32 h = RAUSB_HASH_SEED;
        for (u32 j = 0; j < n; j++)
            h = ((h >> 17 | h << 15) ^ words[i + j]) * RAUSB_HASH_MUL;
        if (h != hashes[c])
        {
            hashes[c] = h;
            changed += n;
            bits |= ((1u << n) - 1) << (i & 31);
        }
        i += n;
        if ((i & 31) == 0 || i == count)
        {
            if (mask)
                mask[m] = bits;
            m++;
            bits = 0;
        }
    }
    for (; mask && m < RA_DELTA_MASK_SIZE / 4; m++)
        mask[m] = 0;
    return changed;
}
#endif

// Copies the words of the chunks `mask` marks (hashChunks) from `src` (`count` words) to `dst`, in order. dst may be
// src: a word only moves to the same or a lower index.
HOT static void gatherChunks(u32* dst, const u32* src, const u32* mask, u32 count)
{
    for (u32 i = 0; i < count; i += RAUSB_CHUNK_WORDS)
    {
        if ((mask[i >> 5] >> (i & 31)) & 1)
        {
            u32 n = count - i < RAUSB_CHUNK_WORDS ? count - i : RAUSB_CHUNK_WORDS;
            copyWords(dst, src + i, n);
            dst += n;
        }
    }
}

// Builds the frame packet with the payload of `group` (none if the list has no such group) in sBlock and returns its
// length. No clearing: the header and the payload are all written, and the transfer ends after them.
// A group with hashes (decodeList) goes as a delta when they are of what the PC has, unless it is time for a full
// packet or the delta wouldn't be smaller; either way the hashes are then of this payload.
static u32 buildFramePacket(u32 group)
{
    u32 buildStart = timingNow();
    u32 payloadLength = 0;
    bool delta = false;
    if (group < sGroupCount)
    {
        u32 first = sGroupStart[group];
        u32* hashes = sHashAt[group] ? sHashes + sHashAt[group] - 1 : 0;
        u32 bit = 1u << (group & 31);
        bool asDelta = hashes && (sHashValid[group >> 5] & bit) && sFullIn[group];
        u8* payload = (u8*)sBlock + RA_FRAME_OFS_PAYLOAD + (asDelta ? RA_DELTA_MASK_SIZE : 0);
        payloadLength = buildPayload(payload, sOps + 2 * first, sGroupStart[group + 1] - first);
        if (hashes)
        {
            for (u32 b = payloadLength; b & 3; b++)
                payload[b] = 0; // the last word as the hash takes it
            u32 words = (payloadLength + 3) >> 2;
            u32* mask = sBlock + RA_FRAME_OFS_PAYLOAD / 4;
            if (asDelta)
            {
                u32 changed = hashChunks(mask, (const u32*)payload, hashes, words);
                u32 deltaLength = RA_DELTA_MASK_SIZE + (changed << 2);
                u32 checkLength = sDeltaCheck ? words << 2 : 0;
                if (deltaLength < payloadLength && deltaLength + checkLength <= RA_FRAME_PAYLOAD_MAX)
                {
                    u32* from = (u32*)payload;
                    if (checkLength)
                    {
                        // the whole payload follows the changed words: move it there first (from its end: it overlaps)
                        for (u32 i = words; i--;)
                            from[changed + i] = from[i];
                        from += changed;
                    }
                    gatherChunks((u32*)payload, from, mask, words);
                    payloadLength = deltaLength + checkLength;
                    delta = true;
                    sFullIn[group]--;
                    sStats.deltaPackets++;
                    sStats.deltaWords += changed;
                }
                else
                    copyWords(mask, (const u32*)payload, words); // full: the payload moves to the mask's place
            }
            else
                hashChunks(0, (const u32*)payload, hashes, words);
            if (!delta)
                sFullIn[group] = RAUSB_DELTA_FULL_EVERY - 1;
            sHashValid[group >> 5] |= bit;
        }
    }

    sSeq++;
    sBlock[0] = sFrameMagic;
    sBlock[1] = sVblanks;
    sBlock[2] = sSeq;
    sBlock[3] = sListVersion | (payloadLength << 16);
    if (sFrameMagic == RA_FRAME3_MAGIC)
    {
        sBlock[4] = group | (delta ? RA_FRAME3_GROUP_DELTA : 0) | ((u32)sGroupCount << 8) | (sSkipOwner << 16);
        sBlock[5] = (sSkipLock & 0xFFFF) | (sSkipHost << 16);
        sBlock[6] = sLoadingVersion | ((u32)sLoadedBlocks << 16) | ((u32)sLoadingBlocks << 24);
    }
    else
    {
        sBlock[4] = sSkipOwner;
        sBlock[5] = sSkipLock;
        sBlock[6] = sSkipHost;
    }
    sBlock[7] = rausb_params.gameCode;
    sStats.buildTicks += timingSince(buildStart);
    return RA_FRAME_HEADER_SIZE + payloadLength;
}

// Writes the packet in sBlock into buffer `buffer` (0 or 1) of EP_IN, and starts sending it if `start`.
static void writeFramePacket(u32 buffer, u32 length, bool start)
{
    u32 sendStart = timingNow();
    cardWrite512(CMD_LO(0xE9, buffer, EP_IN, start ? 1 : 0), cmdHi(length), sBlock, (length + 3) >> 2,
                 SETTINGS_WRITE_512 | latency());
    if (start)
        sTxBusy = true;
    sStats.sendTicks += timingSince(sendStart);
}

HOT_THUMB static u32 linesSince(u16 startLine)
{
    int lines = (int)REG_VCOUNT - (int)startLine; // no division in the blob (no libgcc)
    if (lines < 0)
        lines += 263;
    return (u32)lines;
}

// One EB read inside a wait (the IRQ is still on); events are handled as usual.
HOT_THUMB static void pollOnce(void)
{
    u32 raw = usbGetEvent();
    sStats.ebReads++;
    if ((raw & ~EVENT_LAST_FLAG) == 0)
    {
        sStats.idleReads++;
        return;
    }
    if (raw & EVENT_SETUP_RECEIVED)
        sSetups++;
    handleEvent(raw);
    sEvents++;
}

// Keeps polling events until the frame packet's transfer completes, at most sTxWait scanlines. If it doesn't
// finish, sTxBusy stays set and the next window carries on as before.
HOT_THUMB static void waitTxComplete(void)
{
    u16 startLine = REG_VCOUNT;
    u32 lines = 0;
    sStats.txWaits++;
    while (sTxBusy && (lines = linesSince(startLine)) < sTxWait)
        pollOnce();
    if (!sTxBusy)
        sStats.txWaitDone++;
    sStats.txWaitLines += lines;
}

// Every OUT packet after the first two needs the controller IRQ, which only runs inside the window, so a 512-byte
// block took ~25 frames. While a RAW2 list is arriving, the window stays open a little for its next packets.
static void waitListBlocks(void)
{
    u16 startLine = REG_VCOUNT;
    u32 lines = 0;
    while (sLoadingVersion && sConfigured && (lines = linesSince(startLine)) < sRxWait)
        pollOnce();
    sStats.rxWaitLines += lines;
}

// A packet built but not sent: its sequence number goes to the next packet, and its group keeps its turn; its hashes
// already are of this payload, which the PC never gets, so the group's next packet is full.
static void dropPacket(u32 group)
{
    sSeq--;
    if (group != 0)
        sNextGroup = (u8)group;
    sHashValid[group >> 5] &= ~(1u << (group & 31));
}

// The PC wants the backlog, and would get the packets (as far as the last window knew).
static bool backlogOn(void)
{
    return sBacklogWanted && sGroupCount && sListVersion && sGroup0Bytes <= RA_BACKLOG_GROUP0_MAX && sConfigured &&
           sDtr && !sDormant;
}

// Queues group 0 of this VBlank (ra_protocol.h RA_FRAME4_MAGIC), for one whose packets can't go out. Reads main RAM only,
// never the card bus: it runs while the game's ARM9 has slot-1 too. The payload is built where its record's data goes,
// behind room for the mask, and turned into a delta in place (as buildFramePacket does), unless it is the first record
// or the delta wouldn't be smaller.
static void recordBacklog(void)
{
    if (!backlogOn())
        return;
    u32 words = (sGroup0Bytes + 3u) >> 2;
    u32 need = 2 + RA_DELTA_MASK_SIZE / 4 + words;
    if (sBacklogEnd + need > RAUSB_BACKLOG_WORDS && sBacklogStart)
    {
        sBacklogEnd -= sBacklogStart;
        copyWords(sBacklog, sBacklog + sBacklogStart, sBacklogEnd); // forwards: to a lower address over itself
        sBacklogStart = 0;
    }
    if (sBacklogEnd + need > RAUSB_BACKLOG_WORDS)
    {
        sBacklogDropped++;
        sBacklogHashValid = false; // the next record follows a gap
        return;
    }
    u32* record = sBacklog + sBacklogEnd;
    u32* data = record + 2;
    u8* payload = (u8*)(data + RA_DELTA_MASK_SIZE / 4);
    u32 length = buildPayload(payload, sOps + 2 * sGroupStart[0], sGroupStart[1] - sGroupStart[0]);
    for (u32 b = length; b & 3; b++)
        payload[b] = 0;
    words = (length + 3) >> 2;
    u32 dataWords = words;
    u32 flags = RA_BACKLOG_REC_FULL;
    if (sBacklogHashValid)
    {
        u32 changed = hashChunks(data, (const u32*)payload, sBacklogHashes, words);
        if (RA_DELTA_MASK_SIZE / 4 + changed < words)
        {
            gatherChunks((u32*)payload, (const u32*)payload, data, words);
            dataWords = RA_DELTA_MASK_SIZE / 4 + changed;
            flags = 0;
        }
    }
    else
        hashChunks(0, (const u32*)payload, sBacklogHashes, words);
    if (flags & RA_BACKLOG_REC_FULL)
        copyWords(data, (const u32*)payload, words); // the payload moves to the mask's place
    record[0] = sVblanks;
    record[1] = (dataWords << 2) | (flags << 16);
    sBacklogEnd = (u16)(sBacklogEnd + 2 + dataWords);
    sBacklogHashValid = true;
    sStats.backlogRecords++;
}

// Builds a RAF4 packet in sBlock with as many records from the front of the queue as fit, takes them off the queue and
// returns the packet's length.
static u32 buildBacklogPacket(void)
{
    u32* out = sBlock + RA_FRAME_OFS_PAYLOAD / 4;
    u32 used = 0, records = 0;
    while (sBacklogStart != sBacklogEnd)
    {
        const u32* record = sBacklog + sBacklogStart;
        u32 words = 2 + ((record[1] & 0xFFFF) >> 2);
        if ((used + words) << 2 > RA_FRAME_PAYLOAD_MAX)
            break;
        copyWords(out + used, record, words);
        used += words;
        sBacklogStart = (u16)(sBacklogStart + words);
        records++;
    }
    if (sBacklogStart == sBacklogEnd)
    {
        sBacklogStart = 0;
        sBacklogEnd = 0;
    }
    sSeq++;
    sBlock[0] = RA_FRAME4_MAGIC;
    sBlock[1] = sVblanks;
    sBlock[2] = sSeq;
    sBlock[3] = sListVersion | (used << 18); // payload bytes: used words * 4, in the upper half
    sBlock[4] = ((u32)sGroupCount << 8) | (sSkipOwner << 16);
    sBlock[5] = (sSkipLock & 0xFFFF) | (sSkipHost << 16);
    sBlock[6] = (sBacklogDropped & 0xFFFF) | (records << 16);
    sBlock[7] = rausb_params.gameCode;
    sStats.backlogPackets++;
    return RA_FRAME_HEADER_SIZE + (used << 2);
}

// Sends the queue, oldest first, one packet at a time from buffer 0, each waited for (sTxWait): the first always, more
// while the window is younger than sWindowLines. True when all of it is out and the window can go on with RAF3 packets.
static bool sendBacklog(u16 windowStart)
{
    bool first = true;
    while (sBacklogStart != sBacklogEnd)
    {
        if (sTxBusy || (!first && linesSince(windowStart) >= sWindowLines))
            return false;
        writeFramePacket(0, buildBacklogPacket(), true);
        sBacklogSent = true;
        if (sTxWait)
            waitTxComplete();
        first = false;
    }
    return !sTxBusy;
}

// Group 0, then the groups after it in turn, while the window is younger than sWindowLines and each packet went
// out (a packet must be out before the next can start). A group goes out at most once per window.
//
// The firmware keeps two 512-byte buffers per endpoint (dspico-firmware docs/commands.md: E9 xI, E8 10 PP xI). While
// one packet goes out of one buffer, the next group is built and written to the other, so that work overlaps the
// USB transfer, which is what most of a long window waits for (~1 us per byte, the host's pace); starting the next
// packet is then one E8 10. A packet written ahead is dropped if the one before it doesn't complete in time, the
// window's time is up by then (only for one the window would wait for), the list changed or the port went away: the
// next window starts that group again.
static void sendFramePackets(u16 windowStart)
{
    // A queue left over from VBlanks that couldn't send goes first. If it doesn't all get out, this VBlank joins it:
    // a RAF3 packet now would reach the PC before the VBlanks still queued.
    if (sBacklogStart != sBacklogEnd && !sendBacklog(windowStart))
    {
        recordBacklog();
        return;
    }
    u32 generation = sListGeneration;
    u32 others = sGroupCount > 1 ? sGroupCount - 1u : 0;
    if (!sTxWait)
        others = 0; // without the wait the first packet is still going out when the window ends
    u32 buffer = 0;
    u32 length = buildFramePacket(0);
    writeFramePacket(buffer, length, true);
    for (;;)
    {
        u32 group = 0, staged = 0;
        if (others)
        {
            if (linesSince(windowStart) < sWindowLines)
            {
                group = sNextGroup;
                sNextGroup = (u8)(group + 1 < sGroupCount ? group + 1 : 1);
                staged = buildFramePacket(group);
                writeFramePacket(buffer ^ 1, staged, false);
                others--;
            }
            else
            {
                sStats.windowStops++;
                others = 0;
            }
        }
        if (sTxWait && (length > TX_PRELOAD_BYTES || staged))
            waitTxComplete();
        if (!staged)
            return;
        // Only a packet the window would wait for is too late: one of up to TX_PRELOAD_BYTES goes out on its own, and
        // dropping it would also cost its group's delta base (on SoulSilver the next group was then always late again).
        // A group dropped as late goes out late the next time: a group that can't be built within the window
        // (Pokemon SoulSilver's pointer chains took longer than the 12 lines) would otherwise keep its turn for ever
        // and no group after it would ever be sent.
        bool late = staged > TX_PRELOAD_BYTES && linesSince(windowStart) >= sWindowLines;
        if (late && sDroppedLate)
        {
            late = false;
            sStats.lateSends++;
        }
        if (sTxBusy || late || generation != sListGeneration || !sConfigured || !sDtr)
        {
            if (generation == sListGeneration)
                dropPacket(group);
            else
                sSeq--;
            if (late && !sTxBusy)
            {
                sStats.windowStops++;
                sDroppedLate = true;
            }
            return;
        }
        sDroppedLate = false;
        buffer ^= 1;
        usbCommand(SUB_BEGIN_TRANSFER, EP_IN, (u8)buffer, staged);
        sTxBusy = true;
        sStats.groupPackets++;
        length = staged;
    }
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
    r[17] = sListVersion | ((u32)sOpCount << 16);
    for (u32 i = 0; i < 8; i++)
        r[24 + i] = sLastRaw[(sLastRawPos + i) & 7]; // newest first
    r[27] = rausb_params.trampSkipsPtr ? *(const u32*)rausb_params.trampSkipsPtr : 0xFFFFFFFF; // shown as last[3]
    r[18] = rausb_params.mode;
    r[19] = sSkipSd;
    r[20] = sStats.reconnects;
    r[21] = sTxBusyWindows;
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

    // A frame packet the host never takes (see TX_STUCK_DEFAULT): off the bus and back. Not while the bus is suspended
    // (the PC asleep): a device coming back could wake it.
    if (sReconnectIn)
    {
        sReconnectAsked = false;
        if (--sReconnectIn == 0)
            usbCommand(SUB_CONNECT, 0, 0, 0);
    }
    else if (sReconnectAsked)
        softReconnect();
    else if (sConfigured && sDtr && sTxBusy && !sSuspended)
    {
        if (++sTxBusyWindows >= sTxStuck && sTxStuck)
            softReconnect();
    }
    else
        sTxBusyWindows = 0;
    sStats.txBusyWindows = sTxBusyWindows;

    // not gated on sSuspended: a transfer on a really suspended bus just doesn't complete (sTxBusy)
    if (sConfigured && sDtr && !sTxBusy)
        sendFramePackets(startLine);
    else
    {
        sSkipHost++;
        recordBacklog(); // only while the port is open: the packet before isn't out yet
    }
    if (sLoadingVersion)
        waitListBlocks();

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

// recordBacklog for a VBlank without the card bus, timed (stats 0x98..0xA0) when timing is on and a timer is free.
static void recordSkipped(void)
{
    if (!backlogOn())
        return;
    timingBegin();
    u32 start = timingNow();
    recordBacklog();
    if (sTimer < 0)
        return;
    u32 ticks = timingSince(start);
    timingRelease();
    sStats.recordsTimed++;
    sStats.recordTicks += ticks;
    if (ticks > sStats.recordMaxTicks)
        sStats.recordMaxTicks = ticks;
}

// status: 0 = slot-1 and the card lock are ours, 1 = slot-1 mapped to the arm9, 2 = lock busy,
// 3 = the loader's SD routine was interrupted (counted as a lock skip in the frame header)
void rausb_frame(u32 status)
{
    if (rausb_params.mode == RAUSB_MODE_RETURN)
        return;
    sVblanks++;
    // A VBlank without the card bus still has its group 0 read into the backlog (main RAM only), so the PC gets it later.
    if (status == 1)
    {
        sSkipOwner++;
        recordSkipped();
        return;
    }
    if (status == 3)
        sSkipSd++;
    if (status != 0 || (REG_ROMCTRL & ROMCTRL_BUSY))
    {
        sSkipLock++;
        recordSkipped();
        return;
    }

    u8 cardMode = REG_AUXSPICNT_HI;
    REG_AUXSPICNT_HI = 0x80; // ROM mode, no card transfer interrupt
    usbWindow();
    REG_AUXSPICNT_HI = cardMode;

    // Edges of the cartridge IRQ line inside the window were ours, the game must not see them.
    REG_IF = IRQ_CARD_LINE;
}
