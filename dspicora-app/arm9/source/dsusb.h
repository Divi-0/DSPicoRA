// A minimal USB CDC-ACM device that runs on the DS and drives the DSpico's USB controller through the
// stock firmware's commands E8-EB (dspico-firmware docs/commands.md). The firmware only forwards controller
// calls and queues events; enumeration, control requests and the CDC class all happen here.
//
// Events are only produced while the DS has the controller interrupt enabled (E8 11). dsusb_poll opens
// that window, drains the queue and closes it again, which keeps the cartridge IRQ pin (raised by the
// firmware for every queued event) confined to the window.
#pragma once
#include <nds/ndstypes.h>

typedef struct
{
    bool started;
    bool configured;
    bool dtr;
    bool suspended;
    u8 address;

    // statistics
    u32 events, setups, xferComplete, busResets, suspends, resumes, sofs, unknownEvents, stalls;
    u32 txBytes, txTransfers, rxBytes;
    u32 maxEventsPerPoll;
    u32 badEvents;  // EB reads that returned FFFFFFFF (bus answered too early or is dead), skipped
    u32 lastRaw[8]; // newest raw event words, [0] is the newest
    u32 lastSetup0, lastSetup1;
    u32 rxTransfers, rxShort, lastRxLength; // bulk OUT transfers, those shorter than 512 bytes
    u32 clearHalts;                         // CLEAR_FEATURE(ENDPOINT_HALT) on a non-control endpoint
    u32 setupRing[16][2];                   // last 16 setups (raw event words), setupRing[setups % 16]
} dsusb_state_t;

extern dsusb_state_t gDsUsb;

// Bus timing, see dsusb.c
extern u32 gDsUsbLatencyClocks;
extern u32 gDsUsbCommandGapUs;
extern u32 gDsUsbInitGapUs;

// Optional: called for every setup request except GET_DESCRIPTOR, for logging.
extern void (*dsusb_onSetupLog)(u8 bmRequestType, u8 bRequest, u16 wValue, u16 wIndex, u16 wLength);

// Called with the bytes of every received bulk OUT transfer.
extern void (*dsusb_onReceive)(const u8* data, u32 length);
// Optional: while it returns true, a received block doesn't re-arm the OUT endpoint (flow control).
extern bool (*dsusb_rxHold)(void);
// Re-arms the OUT endpoint if it was held and the hold is over.
void dsusb_resumeRx(void);

// E8 0E + E8 01: clears the event queue, initializes the controller and connects (pull-up on).
// The controller interrupt stays disabled until the first dsusb_poll. Only the first start of a run sends
// E8 01, after the init counter allows it (RA_USB_INITS_*): false = the stock firmware's limit is reached
// (or the counter couldn't be written), nothing was sent and USB stays off.
bool dsusb_start(void);

// USB inits since the cart powered up, from the init counter (RA_USB_INITS_LIMIT at most).
u32 dsusb_initsUsed(void);

// Takes over a device another program left running (the Connect App's hand-over record, RA_HANDOFF_FLAG_*):
// no E8 01, no new enumeration. If the record was stale (the DS restarted since), nothing will ever happen.
void dsusb_adopt(u32 handoffFlags, const u8 lineCoding[7]);

// State for a hand-over record (RA_HANDOFF_FLAG_*), and the CDC line coding (7 bytes).
u32 dsusb_handoffFlags(void);
const u8* dsusb_lineCoding(void);
// No control transfer in progress.
bool dsusb_ctrlIdle(void);

// E8 12 + E8 05 + E8 0E: disconnects. Never E8 0F, which hangs stock firmware (see dsusb.c).
void dsusb_stop(void);

// E8 05 / E8 04
void dsusb_setConnected(bool connected);

// Event window: E8 11 enables the controller interrupt, E8 12 disables it again.
void dsusb_beginWindow(void);
void dsusb_endWindow(void);

// Inside a window: processes events until the queue stays empty for idlePolls consecutive reads or
// maxEvents were processed. Returns the number of events processed.
u32 dsusb_process(u32 maxEvents, u32 idlePolls);

// beginWindow + process + endWindow
u32 dsusb_poll(u32 maxEvents, u32 idlePolls);

// Queues one bulk IN transfer of up to 512 bytes. Returns false when not configured, no terminal has
// the port open (DTR), or the previous transfer has not completed yet.
bool dsusb_write(const void* data, u32 length);

bool dsusb_txBusy(void);
// Whether the OUT endpoint is held back by dsusb_rxHold (not armed).
bool dsusb_rxIsHeld(void);
// E8 0A on any endpoint, for testing what a CLEAR_FEATURE(ENDPOINT_HALT) reply does
void dsusb_debugClearStall(u8 ep);
// E8 10 on the OUT endpoint although it should already be armed. Experiment for the upload stall: if the
// firmware lost the previous arm, data flows again; if not, tinyusb panics ("already available") and the
// firmware hangs until the cart loses power.
void dsusb_debugRearmRx(void);

// Sends one raw E8 sub command without payload; used by the probe.
void dsusb_rawUsbCommand(u8 subCommand);

// One EB read (dequeues one event word).
u32 dsusb_rawGetEvent(void);

// EA / E9 without starting a transfer: the firmware's endpoint buffers survive a DS restart while the
// cart is powered over USB. The in-game stub keeps a status record in endpoint 0x8F's buffer.
void dsusb_rawReadEndpointBuffer(u8 ep, u32* dst512);
void dsusb_rawWriteEndpointBuffer(u8 ep, const u32* src512);
