// A simulated DSpico with stock firmware, as the DS code sees it over the card bus: the card ID (B8) and the USB
// commands E8-EB (dspico-firmware docs/commands.md), the firmware's endpoint buffers, its event queue and the
// USB controller's endpoints and transfers. The PC side is in simhost.h.
//
// What hangs the real firmware until the cart loses power marks the cart as hung: a 4th E8 01 since power-up,
// any E8 0F, an E9/EA/EB with less than 0x30 latency clocks, a transfer started on an endpoint that already has
// one (tinyusb panics). Things the firmware doesn't expect are recorded as faults, among them an E9 into the buffer
// an IN transfer is still sending from (the firmware copies each USB packet out of it as the host takes it). After
// every test the runner fails it if either happened (unit_afterEach).
#pragma once
#include <stdint.h>

#define SIM_LOG_MAX         65536
#define SIM_TRANSFERS_MAX   4096
#define SIM_QUEUE_MAX       1024

#define SIM_EVENT_LAST      0x80000000u // on the word that emptied the queue
#define SIM_EVENT_SOF       0x20000000u
#define SIM_EVENT_XFER      0x30000000u
#define SIM_EVENT_SETUP     0x40000000u
#define SIM_EVENT_BUS_RESET 1
#define SIM_EVENT_UNPLUGGED 2
#define SIM_EVENT_SUSPEND   3
#define SIM_EVENT_RESUME    4

typedef struct
{
    uint8_t cmd[8];
    uint32_t settings;
} SimCommand;

typedef struct
{
    uint8_t ep;
    uint32_t length;    // bytes the device asked to send or receive
    int buffer;         // the endpoint buffer it sends from or receives into (0 or 1)
    uint8_t data[512];  // what the device sent (E9 with a transfer, or E8 10 of a buffer filled before)
} SimTransfer;

typedef struct
{
    uint32_t cardId;
    uint32_t buffers[256][128];         // the firmware's 512-byte endpoint buffers, by endpoint address (index 0)
    uint32_t buffers1[256][128];        // ... the second buffer of each endpoint (index 1: E9 x1, EA xx PP x1, E8 10 PP x1)
    int readOnlyBuffer[256];            // E9 into buffer 0 of this endpoint doesn't stick
    int inits;                          // E8 01 since the cart powered up
    int irqEnabled;                     // E8 11 .. E8 12
    int connected;
    uint8_t address;
    int open[256];
    int stalls[256];
    int clearStalls[256];
    SimTransfer* active[256];           // transfer in progress per endpoint, NULL = none

    SimTransfer transfers[SIM_TRANSFERS_MAX]; // every transfer started, in order (a ring)
    int transferCount;

    uint32_t queue[SIM_QUEUE_MAX];      // events the DS can read with EB
    int queueHead, queueCount;
    uint32_t held[SIM_QUEUE_MAX];       // events raised while the controller interrupt was off
    int heldCount;

    SimCommand log[SIM_LOG_MAX];        // every card command, in order
    int logCount;

    int hostTakesIn;                    // the PC reads every bulk IN transfer as soon as it starts
    int hostTakesInLimit;               // > 0: ... only this many more, then hostTakesIn goes back to 0
    uint32_t delayUs;                   // card_delayUs total (Connect App)

    int hung;
    int faults;
    char fault[256];                    // the first hang or fault
} SimCart;

extern SimCart gSim;

// The card bus: one command with its data. `words` 32-bit words go to the cart (write settings) or come back
// (read settings); the settings decide the direction, the size and the latency.
void simcart_transfer(const uint8_t cmd[8], uint32_t settings, uint32_t* data, uint32_t words);
// Data words a ROMCTRL value moves (block size bits 24-26).
uint32_t simcart_words(uint32_t settings);
void simcart_fault(int hang, const char* format, ...) __attribute__((format(printf, 2, 3)));

// Starts a transfer as if the device had asked for it, without a card command (a device left running by an
// earlier program), from or into buffer 0. Same checks as a started transfer.
SimTransfer* sim_startTransfer(uint8_t ep, uint32_t length, const uint8_t* data);
// Buffer `index` (0 or 1) of endpoint `ep`.
uint32_t* sim_buffer(uint8_t ep, int index);

// Raises an event: queued at once while the controller interrupt is on, else held until E8 11.
void sim_event(uint32_t word);// The PC resets the bus: the controller closes every endpoint but EP0 and reports it.
void sim_busReset(void);

// Card commands since the cart powered up (or since log index `from`): cmd = first byte, sub = second byte
// (the E8 sub command; -1 = any).
int sim_count(uint8_t cmd, int sub);
int sim_countSince(int from, uint8_t cmd, int sub);
// E9/EA/EB/E8 commands whose third byte (the endpoint) is `ep`.
int sim_countEp(uint8_t cmd, uint8_t ep);
int sim_countEpSince(int from, uint8_t cmd, uint8_t ep);
// The most recent command with this first byte, NULL if none.
const SimCommand* sim_lastCommand(uint8_t cmd);
// The most recent transfer started on `ep`, NULL if none.
SimTransfer* sim_lastTransfer(uint8_t ep);
int sim_transfersOn(uint8_t ep);

// The USB init counter record (RA_USB_INITS_*) in the firmware's buffer, and the count it holds (0 = none).
void sim_setInits(uint32_t count);
uint32_t sim_inits(void);

// Main RAM (0x02000000..0x03000000) is mapped at its DS address for the tests.
uint8_t* sim_ram(uint32_t address);
