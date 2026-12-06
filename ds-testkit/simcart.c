// The simulated DSpico, see simcart.h.
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include "simcart.h"
#include "unit.h"

#define ROMCTRL_WRITE       0x40000000u
#define MIN_LATENCY         0x30 // 0x020 killed the bus in the hardware sweep, 0x030 worked

#define MAIN_RAM            0x02000000u
#define MAIN_RAM_SIZE       0x01000000u

SimCart gSim = { .cardId = 0x00001FC2 };

void simcart_fault(int hang, const char* format, ...)
{
    // keep the first message, unless this is the first hang
    if (gSim.fault[0] == 0 || (hang && !gSim.hung))
    {
        va_list args;
        va_start(args, format);
        vsnprintf(gSim.fault, sizeof(gSim.fault), format, args);
        va_end(args);
    }
    if (hang)
        gSim.hung = 1;
    else
        gSim.faults++;
}

uint32_t simcart_words(uint32_t settings)
{
    uint32_t blockSize = (settings >> 24) & 7;
    if (blockSize == 0)
        return 0;
    if (blockSize == 7)
        return 1;
    return (0x100u << blockSize) / 4;
}

// ------------------------------------------------------------------------------------------------ USB controller

static void pushQueue(uint32_t word)
{
    if (gSim.queueCount == SIM_QUEUE_MAX)
    {
        simcart_fault(0, "event queue overflow");
        return;
    }
    gSim.queue[(gSim.queueHead + gSim.queueCount) % SIM_QUEUE_MAX] = word;
    gSim.queueCount++;
}

void sim_event(uint32_t word)
{
    if (gSim.irqEnabled)
        pushQueue(word);
    else if (gSim.heldCount < SIM_QUEUE_MAX)
        gSim.held[gSim.heldCount++] = word;
}

static uint32_t popEvent(void)
{
    if (gSim.queueCount == 0)
        return 0;
    uint32_t word = gSim.queue[gSim.queueHead];
    gSim.queueHead = (gSim.queueHead + 1) % SIM_QUEUE_MAX;
    gSim.queueCount--;
    return gSim.queueCount == 0 ? word | SIM_EVENT_LAST : word;
}

static void clearEvents(void)
{
    gSim.queueCount = 0;
    gSim.heldCount = 0;
}

static void resetController(void)
{
    memset(gSim.open, 0, sizeof(gSim.open));
    memset(gSim.active, 0, sizeof(gSim.active));
    gSim.address = 0;
}

SimTransfer* sim_startTransfer(uint8_t ep, uint32_t length, const uint8_t* data)
{
    if (gSim.active[ep])
    {
        simcart_fault(1, "transfer started on 0x%02X while one is in progress (tinyusb panics)", ep);
        return NULL;
    }
    if ((ep & 0x7F) != 0 && !gSim.open[ep])
        simcart_fault(0, "transfer on endpoint 0x%02X, which isn't open", ep);
    if (length > 512 && (ep & 0x80))
        simcart_fault(0, "IN transfer of %u bytes on 0x%02X (at most 512)", length, ep);
    SimTransfer* t = &gSim.transfers[gSim.transferCount % SIM_TRANSFERS_MAX];
    gSim.transferCount++;
    memset(t, 0, sizeof(*t));
    t->ep = ep;
    t->length = length;
    if (data)
        memcpy(t->data, data, length < 512 ? length : 512);
    gSim.active[ep] = t;
    return t;
}

uint32_t* sim_buffer(uint8_t ep, int index)
{
    return index ? gSim.buffers1[ep] : gSim.buffers[ep];
}

static void hostTakesInAtOnce(uint8_t ep)
{
    SimTransfer* t = gSim.active[ep];
    if (!gSim.hostTakesIn || !t || !(ep & 0x80) || ep == 0x80)
        return;
    gSim.active[ep] = NULL;
    sim_event(SIM_EVENT_XFER | (t->length << 8) | ep);
    if (gSim.hostTakesInLimit > 0 && --gSim.hostTakesInLimit == 0)
        gSim.hostTakesIn = 0;
}

static void usbCommand(const uint8_t cmd[8])
{
    uint8_t sub = cmd[1], ep = cmd[2];
    uint32_t tail = ((uint32_t)cmd[4] << 24) | (cmd[5] << 16) | (cmd[6] << 8) | cmd[7];
    switch (sub)
    {
        case 0x01: // init, also connects
            if (++gSim.inits >= 4)
            {
                simcart_fault(1, "E8 01 number %d since the cart powered up: no IRQ slot left", gSim.inits);
                return;
            }
            resetController();
            gSim.connected = 1;
            break;
        case 0x04:
            gSim.connected = 1;
            break;
        case 0x05:
            gSim.connected = 0;
            break;
        case 0x08: // close all endpoints but EP0
            for (int e = 0; e < 256; e++)
            {
                if ((e & 0x7F) == 0)
                    continue;
                gSim.open[e] = 0;
                gSim.active[e] = NULL;
            }
            break;
        case 0x09:
            gSim.stalls[ep]++;
            break;
        case 0x0A:
            gSim.clearStalls[ep]++;
            break;
        case 0x0C:
            gSim.address = ep;
            break;
        case 0x0D:
            if (gSim.open[ep])
                simcart_fault(0, "endpoint 0x%02X opened twice", ep);
            gSim.open[ep] = 1;
            break;
        case 0x0E:
            clearEvents();
            break;
        case 0x0F:
            simcart_fault(1, "E8 0F (deinit) always hangs the stock firmware");
            break;
        case 0x10: // E8 10 PP xI: from (IN) or into (OUT) buffer I
        {
            int index = cmd[3] & 1;
            const uint8_t* data = (ep & 0x80) && tail <= 512 ? (const uint8_t*)sim_buffer(ep, index) : NULL;
            SimTransfer* t = sim_startTransfer(ep, tail, data);
            if (t)
                t->buffer = index;
            hostTakesInAtOnce(ep);
            break;
        }
        case 0x11:
            gSim.irqEnabled = 1;
            for (int i = 0; i < gSim.heldCount; i++)
                pushQueue(gSim.held[i]);
            gSim.heldCount = 0;
            break;
        case 0x12:
            gSim.irqEnabled = 0;
            break;
        default:
            simcart_fault(0, "unknown USB command E8 %02X", sub);
            break;
    }
}

static void writeData(const uint8_t cmd[8], const uint32_t* data, uint32_t words)
{
    // E9 xI PP xT: buffer I, T = start a transfer from it
    uint8_t ep = cmd[2];
    int index = cmd[1] & 1;
    int start = cmd[3] != 0;
    uint32_t length = ((uint32_t)cmd[4] << 24) | (cmd[5] << 16) | (cmd[6] << 8) | cmd[7];
    SimTransfer* sending = gSim.active[ep];
    if (words > 0 && (ep & 0x80) && sending && sending->buffer == index)
        simcart_fault(0, "E9 into buffer %d of 0x%02X while a transfer still sends from it", index, ep);
    if (words > 0 && !(index == 0 && gSim.readOnlyBuffer[ep]))
        memcpy(sim_buffer(ep, index), data, words * 4);
    if (!start)
        return;
    if (words == 0 && length != 0)
        simcart_fault(0, "E9 of %u bytes on 0x%02X without a payload", length, ep);
    SimTransfer* t = sim_startTransfer(ep, length, words ? (const uint8_t*)data : NULL);
    if (t)
        t->buffer = index;
    hostTakesInAtOnce(ep);
}

void sim_busReset(void)
{
    resetController(); // tinyusb closes every endpoint but EP0
    sim_event(SIM_EVENT_BUS_RESET);
}

// ------------------------------------------------------------------------------------------------ card bus

void simcart_transfer(const uint8_t cmd[8], uint32_t settings, uint32_t* data, uint32_t words)
{
    if (gSim.logCount < SIM_LOG_MAX)
    {
        SimCommand* entry = &gSim.log[gSim.logCount];
        memcpy(entry->cmd, cmd, 8);
        entry->settings = settings;
    }
    gSim.logCount++;

    int write = (settings & ROMCTRL_WRITE) != 0;
    if (words != simcart_words(settings))
        simcart_fault(0, "command %02X moves %u words, but its settings %08X say %u", cmd[0], words, settings,
            simcart_words(settings));
    if (gSim.hung)
    {
        if (!write)
            for (uint32_t i = 0; i < words; i++)
                data[i] = 0xFFFFFFFF;
        return;
    }

    // E9-EB are handled after the second command word: the DS has to wait before it clocks data
    if (cmd[0] >= 0xE9 && cmd[0] <= 0xEB && words > 0 && (settings & 0x1FFF) < MIN_LATENCY)
    {
        simcart_fault(1, "command %02X with latency 0x%03X kills the bus (0x030 at least)", cmd[0], settings & 0x1FFF);
        return;
    }

    switch (cmd[0])
    {
        case 0xB8: // card ID
            if (words == 1 && !write)
                data[0] = gSim.cardId;
            else
                simcart_fault(0, "B8 with settings %08X", settings);
            break;
        case 0xE8:
            if (words != 0)
                simcart_fault(0, "E8 %02X with a payload", cmd[1]);
            usbCommand(cmd);
            break;
        case 0xE9:
            if (!write && words > 0)
                simcart_fault(0, "E9 with read settings");
            writeData(cmd, data, write ? words : 0);
            break;
        case 0xEA:
            if (write || words != 128)
                simcart_fault(0, "EA with settings %08X", settings);
            else
                memcpy(data, sim_buffer(cmd[2], cmd[3] & 1), 512); // EA xx PP xI
            break;
        case 0xEB:
            if (write || words != 1)
                simcart_fault(0, "EB with settings %08X", settings);
            else
                data[0] = popEvent();
            break;
        default:
            simcart_fault(0, "unknown card command %02X", cmd[0]);
            break;
    }
}

// ------------------------------------------------------------------------------------------------ queries

int sim_countSince(int from, uint8_t cmd, int sub)
{
    int n = 0;
    int end = gSim.logCount < SIM_LOG_MAX ? gSim.logCount : SIM_LOG_MAX;
    for (int i = from; i < end; i++)
        if (gSim.log[i].cmd[0] == cmd && (sub < 0 || gSim.log[i].cmd[1] == sub))
            n++;
    return n;
}

int sim_count(uint8_t cmd, int sub)
{
    return sim_countSince(0, cmd, sub);
}

int sim_countEpSince(int from, uint8_t cmd, uint8_t ep)
{
    int n = 0;
    int end = gSim.logCount < SIM_LOG_MAX ? gSim.logCount : SIM_LOG_MAX;
    for (int i = from; i < end; i++)
        if (gSim.log[i].cmd[0] == cmd && gSim.log[i].cmd[2] == ep)
            n++;
    return n;
}

int sim_countEp(uint8_t cmd, uint8_t ep)
{
    return sim_countEpSince(0, cmd, ep);
}

const SimCommand* sim_lastCommand(uint8_t cmd)
{
    int end = gSim.logCount < SIM_LOG_MAX ? gSim.logCount : SIM_LOG_MAX;
    for (int i = end - 1; i >= 0; i--)
        if (gSim.log[i].cmd[0] == cmd)
            return &gSim.log[i];
    return NULL;
}

SimTransfer* sim_lastTransfer(uint8_t ep)
{
    int oldest = gSim.transferCount > SIM_TRANSFERS_MAX ? gSim.transferCount - SIM_TRANSFERS_MAX : 0;
    for (int i = gSim.transferCount - 1; i >= oldest; i--)
    {
        SimTransfer* t = &gSim.transfers[i % SIM_TRANSFERS_MAX];
        if (t->ep == ep)
            return t;
    }
    return NULL;
}

int sim_transfersOn(uint8_t ep)
{
    int n = 0;
    int oldest = gSim.transferCount > SIM_TRANSFERS_MAX ? gSim.transferCount - SIM_TRANSFERS_MAX : 0;
    for (int i = oldest; i < gSim.transferCount; i++)
        if (gSim.transfers[i % SIM_TRANSFERS_MAX].ep == ep)
            n++;
    return n;
}

// RA_USB_INITS_*: magic "RAI1", ~magic, count, ~count in the buffer of endpoint 0x0E
#define INITS_EP    0x0E
#define INITS_MAGIC 0x31494152u

void sim_setInits(uint32_t count)
{
    uint32_t* r = gSim.buffers[INITS_EP];
    r[0] = INITS_MAGIC;
    r[1] = ~INITS_MAGIC;
    r[2] = count;
    r[3] = ~count;
    gSim.inits = (int)count;
}

uint32_t sim_inits(void)
{
    const uint32_t* r = gSim.buffers[INITS_EP];
    if (r[0] == INITS_MAGIC && r[1] == ~INITS_MAGIC && r[3] == ~r[2])
        return r[2];
    return 0;
}

uint8_t* sim_ram(uint32_t address)
{
    if (address < MAIN_RAM || address >= MAIN_RAM + MAIN_RAM_SIZE)
        FAIL("0x%08X is outside main RAM", address);
    return (uint8_t*)(uintptr_t)address;
}

// ------------------------------------------------------------------------------------------------ runner hooks

void unit_beforeAll(void)
{
    // The stub reads watched addresses directly, so main RAM has to be where it is on the DS.
    void* ram = mmap((void*)(uintptr_t)MAIN_RAM, MAIN_RAM_SIZE, PROT_READ | PROT_WRITE,
        MAP_PRIVATE | MAP_ANONYMOUS | MAP_FIXED_NOREPLACE, -1, 0);
    if (ram != (void*)(uintptr_t)MAIN_RAM)
    {
        fprintf(stderr, "can't map main RAM at 0x%08X (build with -m32)\n", MAIN_RAM);
        exit(2);
    }
}

void unit_afterEach(void)
{
    if (gSim.hung)
        FAIL("the cart firmware hung: %s", gSim.fault);
    if (gSim.faults)
        FAIL("%d unexpected card command(s), first: %s", gSim.faults, gSim.fault);
}
