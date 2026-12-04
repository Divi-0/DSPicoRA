#include <string.h>
#include <nds.h>
#include "card.h"
#include "dsusb.h"
#include "ra_protocol.h"

// Includes the hand-over to the next game's stub (dsusb_adopt, dsusb_handoffFlags).

// ---------------------------------------------------------------------------------------------
// Firmware interface (dspico-firmware: docs/commands.md, src/usbEventQueue.h)
// ---------------------------------------------------------------------------------------------

#define CMD_USB_COMMAND     0xE8
#define CMD_USB_WRITE_DATA  0xE9
#define CMD_USB_READ_DATA   0xEA
#define CMD_USB_GET_EVENT   0xEB

#define SUB_INIT                0x01
#define SUB_CONNECT             0x04
#define SUB_DISCONNECT          0x05
#define SUB_EP_CLOSE_ALL        0x08
#define SUB_EP_STALL            0x09
#define SUB_EP_CLEAR_STALL      0x0A // dcd_edpt_clear_stall: also resets the data toggle to DATA0
#define SUB_FINISH_SET_ADDRESS  0x0C
#define SUB_EP_OPEN             0x0D
#define SUB_CLEAR_EVENT_QUEUE   0x0E
#define SUB_DEINIT              0x0F
#define SUB_BEGIN_TRANSFER      0x10
#define SUB_INTERRUPT_ENABLE    0x11
#define SUB_INTERRUPT_DISABLE   0x12

#define EVENT_LAST_FLAG         0x80000000u // set on the word that emptied the queue
#define EVENT_NONE              0
#define EVENT_BUS_RESET         1
#define EVENT_UNPLUGGED         2
#define EVENT_SUSPEND           3
#define EVENT_RESUME            4
#define EVENT_SOF               0x20000000u
#define EVENT_XFER_COMPLETE     0x30000000u
#define EVENT_SETUP_RECEIVED    0x40000000u

#define XFER_CONTROL    0
#define XFER_BULK       2
#define XFER_INTERRUPT  3

// ---------------------------------------------------------------------------------------------
// Device: CDC-ACM, same identity and endpoint layout as the RA firmware's own channel
// ---------------------------------------------------------------------------------------------

#define USB_VID         0x1209 // pid.codes test VID/PID, see protocol/PROTOCOL.md
#define USB_PID         0x0001
#define EP_NOTIFY       0x81
#define EP_OUT          0x02
#define EP_IN           0x82
#define BULK_SIZE       64

static const u8 sDeviceDescriptor[18] =
{
    18, 1,
    0x00, 0x02,             // bcdUSB 2.00
    0xEF, 0x02, 0x01,       // miscellaneous class, IAD
    64,                     // EP0 max packet size
    USB_VID & 0xFF, USB_VID >> 8,
    USB_PID & 0xFF, USB_PID >> 8,
    0x01, 0x01,             // bcdDevice 1.01: DS-driven
    1, 2, 3,
    1
};

#define CONFIG_TOTAL_LENGTH 75

static const u8 sConfigDescriptor[CONFIG_TOTAL_LENGTH] =
{
    9, 2, CONFIG_TOTAL_LENGTH, 0, 2, 1, 0, 0x80, 50,
    8, 11, 0, 2, 0x02, 0x02, 0x00, 0,                   // interface association
    9, 4, 0, 0, 1, 0x02, 0x02, 0x00, 0,                 // interface 0: CDC communication, ACM
    5, 0x24, 0x00, 0x20, 0x01,                          // header, CDC 1.20
    5, 0x24, 0x01, 0x00, 1,                             // call management
    4, 0x24, 0x02, 0x02,                                // ACM
    5, 0x24, 0x06, 0, 1,                                // union
    7, 5, EP_NOTIFY, XFER_INTERRUPT, 8, 0, 16,
    9, 4, 1, 0, 2, 0x0A, 0x00, 0x00, 0,                 // interface 1: CDC data
    7, 5, EP_OUT, XFER_BULK, BULK_SIZE, 0, 0,
    7, 5, EP_IN, XFER_BULK, BULK_SIZE, 0, 0,
};

static const char* const sStrings[] = { 0, "DSPicoRA", "DSpico RA channel (DS-driven)", "RA0002" };

// ---------------------------------------------------------------------------------------------

dsusb_state_t gDsUsb;
void (*dsusb_onReceive)(const u8* data, u32 length);
bool (*dsusb_rxHold)(void);
void (*dsusb_onSetupLog)(u8 bmRequestType, u8 bRequest, u16 wValue, u16 wIndex, u16 wLength);

enum { CTRL_IDLE, CTRL_DATA_IN, CTRL_DATA_OUT, CTRL_STATUS_IN, CTRL_STATUS_OUT };

static u32 sBlock[128] ALIGN(4); // 512 byte transfer block
static u8 sCtrlStage;
static u8 sBmRequestType, sBRequest;
static u16 sWValue, sWIndex, sWLength;
static bool sAddressPending;
static u8 sPendingAddress;
static bool sTxBusy;
static bool sRxHeld; // OUT not re-armed because the receiver is full: the host gets NAKs
static u8 sLineCoding[7] = { 0x00, 0xC2, 0x01, 0x00, 0, 0, 8 }; // 115200 8N1, informational

u32 gDsUsbLatencyClocks = 0x100;  // ~38 us at 6.7 MHz before reply data (EB, EA, E9 payload)
u32 gDsUsbCommandGapUs = 50;      // after every E8, so its handler is done before the next command
u32 gDsUsbInitGapUs = 5000;       // after E8 01 / E8 0F (controller reset)

#define SETTINGS_EVENT  (CARD_SETTINGS_READ_4 | CARD_LATENCY(gDsUsbLatencyClocks))
#define SETTINGS_READ   (CARD_SETTINGS_READ_512 | CARD_LATENCY(gDsUsbLatencyClocks))
#define SETTINGS_WRITE  (CARD_SETTINGS_WRITE_512 | CARD_LATENCY(gDsUsbLatencyClocks))

static void usbCommand(u8 sub, u8 b2, u8 b3, u32 tail)
{
    const u8 cmd[8] = { CMD_USB_COMMAND, sub, b2, b3, tail >> 24, tail >> 16, tail >> 8, tail };
    card_cmdNone(cmd, CARD_SETTINGS_NONE);
    card_delayUs(sub == SUB_INIT || sub == SUB_DEINIT ? gDsUsbInitGapUs : gDsUsbCommandGapUs);
}

void dsusb_rawUsbCommand(u8 subCommand)
{
    usbCommand(subCommand, 0, 0, 0);
}

void dsusb_rawReadEndpointBuffer(u8 ep, u32* dst512)
{
    const u8 cmd[8] = { CMD_USB_READ_DATA, 0, ep, 0, 0, 0, 0, 0 };
    card_cmdRead512(cmd, dst512, SETTINGS_READ);
}

void dsusb_rawWriteEndpointBuffer(u8 ep, const u32* src512)
{
    const u8 cmd[8] = { CMD_USB_WRITE_DATA, 0, ep, 0, 0, 0, 2, 0 }; // 512 bytes, no transfer
    card_cmdWrite512(cmd, src512, SETTINGS_WRITE);
}

u32 dsusb_rawGetEvent(void)
{
    const u8 cmd[8] = { CMD_USB_GET_EVENT, 0, 0, 0, 0, 0, 0, 0 };
    return card_cmdRead4(cmd, SETTINGS_EVENT);
}

// Copies data into the endpoint buffer and, with start, begins the transfer.
static void writeData(u8 ep, const void* data, u32 length, bool startTransfer)
{
    const u8 cmd[8] = { CMD_USB_WRITE_DATA, 0, ep, startTransfer ? 1 : 0, length >> 24, length >> 16, length >> 8, length };
    if (startTransfer && length == 0)
    {
        card_cmdNone(cmd, CARD_SETTINGS_NONE); // zero length transfer: no payload
        card_delayUs(gDsUsbCommandGapUs);
        return;
    }
    memset(sBlock, 0, sizeof(sBlock));
    memcpy(sBlock, data, length);
    card_cmdWrite512(cmd, sBlock, SETTINGS_WRITE);
}

static void readData(u8 ep, u32* dst512)
{
    const u8 cmd[8] = { CMD_USB_READ_DATA, 0, ep, 0, 0, 0, 0, 0 };
    card_cmdRead512(cmd, dst512, SETTINGS_READ);
}

static void beginTransfer(u8 ep, u32 length)
{
    usbCommand(SUB_BEGIN_TRANSFER, ep, 0, length);
}

static void openEndpoint(u8 ep, u8 type, u16 maxPacket)
{
    usbCommand(SUB_EP_OPEN, ep, type, maxPacket);
}

// ---------------------------------------------------------------------------------------------
// Control endpoint
// ---------------------------------------------------------------------------------------------

static void ctrlStall(void)
{
    usbCommand(SUB_EP_STALL, 0x80, 0, 0);
    usbCommand(SUB_EP_STALL, 0x00, 0, 0);
    sCtrlStage = CTRL_IDLE;
    gDsUsb.stalls++;
}

// Control IN data goes out in pieces of at most one packet: the firmware's EP0 is single buffered,
// and a longer dcd_edpt_xfer reports completion after the first 64 bytes (tinyusb's usbd_control
// also never passes more than CFG_TUD_ENDPOINT0_SIZE to the driver).
#define EP0_SIZE 64
static u8 sCtrlData[256];
static u32 sCtrlLength, sCtrlOffset;
static bool sCtrlNeedsZlp;

static void ctrlSendNextPiece(void)
{
    u32 piece = sCtrlLength - sCtrlOffset;
    if (piece > EP0_SIZE)
        piece = EP0_SIZE;
    writeData(0x80, sCtrlData + sCtrlOffset, piece, true);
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
    // a reply shorter than requested that ends on a full packet needs a zero length packet
    sCtrlNeedsZlp = length < sWLength && (length % EP0_SIZE) == 0;
    sCtrlStage = CTRL_DATA_IN;
    ctrlSendNextPiece();
}

static void ctrlStatusIn(void)
{
    sCtrlStage = CTRL_STATUS_IN;
    beginTransfer(0x80, 0);
}

// 512 bytes, so a whole upload block is one transfer; shorter writes from a terminal end with a short
// packet and complete right away.
static void armRx(void)
{
    beginTransfer(EP_OUT, 512);
}

static void resetDeviceState(void)
{
    gDsUsb.configured = false;
    gDsUsb.dtr = false;
    gDsUsb.address = 0;
    sAddressPending = false;
    sCtrlStage = CTRL_IDLE;
    sTxBusy = false;
    sRxHeld = false;
}

static bool getDescriptor(void)
{
    u8 type = sWValue >> 8;
    u8 index = sWValue & 0xFF;
    switch (type)
    {
        case 1:
            ctrlDataIn(sDeviceDescriptor, sizeof(sDeviceDescriptor));
            return true;
        case 2:
            ctrlDataIn(sConfigDescriptor, sizeof(sConfigDescriptor));
            return true;
        case 3:
        {
            u8 desc[2 + 2 * 40];
            u32 length;
            if (index == 0)
            {
                desc[2] = 0x09; // English (US)
                desc[3] = 0x04;
                length = 4;
            }
            else if (index < sizeof(sStrings) / sizeof(sStrings[0]))
            {
                const char* s = sStrings[index];
                length = 2;
                while (*s && length < sizeof(desc))
                {
                    desc[length++] = (u8)*s++;
                    desc[length++] = 0;
                }
            }
            else
            {
                return false; // includes the Microsoft OS string 0xEE
            }
            desc[0] = (u8)length;
            desc[1] = 3;
            ctrlDataIn(desc, length);
            return true;
        }
        default:
            return false; // device qualifier etc.: full speed only
    }
}

static bool handleStandardRequest(void)
{
    switch (sBRequest)
    {
        case 6: // GET_DESCRIPTOR
            return getDescriptor();
        case 5: // SET_ADDRESS, applied after the status stage
            sPendingAddress = sWValue & 0x7F;
            sAddressPending = true;
            ctrlStatusIn();
            return true;
        case 9: // SET_CONFIGURATION
            if (sWValue == 1)
            {
                if (!gDsUsb.configured)
                {
                    openEndpoint(EP_NOTIFY, XFER_INTERRUPT, 8);
                    openEndpoint(EP_OUT, XFER_BULK, BULK_SIZE);
                    openEndpoint(EP_IN, XFER_BULK, BULK_SIZE);
                    gDsUsb.configured = true;
                    sTxBusy = false;
                    armRx();
                }
            }
            else
            {
                usbCommand(SUB_EP_CLOSE_ALL, 0, 0, 0);
                gDsUsb.configured = false;
                gDsUsb.dtr = false;
            }
            ctrlStatusIn();
            return true;
        case 8: // GET_CONFIGURATION
        {
            u8 value = gDsUsb.configured ? 1 : 0;
            ctrlDataIn(&value, 1);
            return true;
        }
        case 0: // GET_STATUS
        {
            static const u8 zero[2] = { 0, 0 };
            ctrlDataIn(zero, 2);
            return true;
        }
        case 10: // GET_INTERFACE
        {
            u8 value = 0;
            ctrlDataIn(&value, 1);
            return true;
        }
        case 1: // CLEAR_FEATURE
            // ENDPOINT_HALT on a bulk/interrupt endpoint: the host resets its data toggle to DATA0,
            // so the device has to as well (USB 2.0 9.4.5). Without it the next OUT packet with the
            // "wrong" toggle is ACKed and dropped by the controller, and a 512-byte block never completes.
            if ((sBmRequestType & 0x1F) == 2 && sWValue == 0 && (sWIndex & 0x7F) != 0)
            {
                usbCommand(SUB_EP_CLEAR_STALL, sWIndex & 0xFF, 0, 0);
                gDsUsb.clearHalts++;
            }
            ctrlStatusIn();
            return true;
        case 11: // SET_INTERFACE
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
        case 0x20: // SET_LINE_CODING: 7 bytes OUT data stage
            if (sWLength == 0 || sWLength > 64)
                return false;
            sCtrlStage = CTRL_DATA_OUT;
            beginTransfer(0x00, sWLength);
            return true;
        case 0x21: // GET_LINE_CODING
            ctrlDataIn(sLineCoding, sizeof(sLineCoding));
            return true;
        case 0x22: // SET_CONTROL_LINE_STATE
            gDsUsb.dtr = (sWValue & 1) != 0;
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
    gDsUsb.setups++;
    gDsUsb.lastSetup0 = word0;
    gDsUsb.lastSetup1 = word1;
    sBmRequestType = (((word0 >> 29) & 1) << 7) | ((word1 >> 24) & 0x7F);
    sBRequest = (word1 >> 16) & 0xFF;
    sWValue = word1 & 0xFFFF;
    sWIndex = word0 & 0xFFFF;
    sWLength = (word0 >> 16) & 0x1FFF;
    sCtrlStage = CTRL_IDLE; // a new setup aborts whatever was going on
    gDsUsb.setupRing[(gDsUsb.setups - 1) % 16][0] = word0;
    gDsUsb.setupRing[(gDsUsb.setups - 1) % 16][1] = word1;
    if (dsusb_onSetupLog && !(sBmRequestType == 0x80 && sBRequest == 6))
        dsusb_onSetupLog(sBmRequestType, sBRequest, sWValue, sWIndex, sWLength);

    bool handled = false;
    switch ((sBmRequestType >> 5) & 3)
    {
        case 0: handled = handleStandardRequest(); break;
        case 1: handled = handleClassRequest(); break;
    }
    if (!handled)
        ctrlStall();
}

static void onXferComplete(u8 ep, u32 length)
{
    gDsUsb.xferComplete++;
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
                    beginTransfer(0x00, 0); // host's zero length status packet
                }
            }
            else if (sCtrlStage == CTRL_STATUS_IN)
            {
                if (sAddressPending)
                {
                    sAddressPending = false;
                    gDsUsb.address = sPendingAddress;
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
                    readData(0x00, sBlock);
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
            gDsUsb.txTransfers++;
            gDsUsb.txBytes += length;
            break;
        case EP_OUT:
            gDsUsb.rxTransfers++;
            gDsUsb.lastRxLength = length;
            if (length < 512)
                gDsUsb.rxShort++;
            if (length > 0)
            {
                readData(EP_OUT, sBlock);
                gDsUsb.rxBytes += length;
                if (dsusb_onReceive)
                    dsusb_onReceive((const u8*)sBlock, length > 512 ? 512 : length);
            }
            if (gDsUsb.configured)
            {
                if (dsusb_rxHold && dsusb_rxHold())
                    sRxHeld = true;
                else
                    armRx();
            }
            break;
    }
}

static void handleEvent(u32 raw)
{
    u32 event = raw & ~EVENT_LAST_FLAG;
    for (int i = 7; i > 0; i--)
        gDsUsb.lastRaw[i] = gDsUsb.lastRaw[i - 1];
    gDsUsb.lastRaw[0] = raw;
    gDsUsb.events++;

    if (event & EVENT_SETUP_RECEIVED)
    {
        u32 word1 = dsusb_rawGetEvent() & ~EVENT_LAST_FLAG; // second half of the 64 bit event
        onSetup(event, word1);
    }
    else if ((event & EVENT_XFER_COMPLETE) == EVENT_XFER_COMPLETE)
    {
        onXferComplete(event & 0xFF, (event >> 8) & 0xFFFFF);
    }
    else if (event & EVENT_SOF)
    {
        gDsUsb.sofs++;
    }
    else
    {
        switch (event)
        {
            case EVENT_BUS_RESET:
                gDsUsb.busResets++;
                resetDeviceState();
                break;
            case EVENT_UNPLUGGED:
                resetDeviceState();
                break;
            case EVENT_SUSPEND:
                gDsUsb.suspends++;
                gDsUsb.suspended = true;
                break;
            case EVENT_RESUME:
                gDsUsb.resumes++;
                gDsUsb.suspended = false;
                break;
            default:
                gDsUsb.unknownEvents++;
                break;
        }
    }
}

// ---------------------------------------------------------------------------------------------

// Stock firmware limits (dspico-firmware src/ntrCardRomGameUsb.cpp + pico-sdk irq.c):
// - every E8 01 (dcd_init) adds a shared USB IRQ handler and nothing removes it, not even a card
//   reset; pico-sdk has 4 slots, the 5th init hits a hard_assert and the firmware hangs until the
//   cart loses power. So E8 01 only once per DS start.
// - E8 0F (dcd_deinit) runs inside the PIO IRQ and irq_remove_handler's hard_assert rejects that:
//   it always hangs the firmware. Never send it; disconnect (E8 05) instead.
// Each init is counted in the firmware buffer of an unused endpoint (RA_USB_INITS_* in ra_protocol.h), so
// no program sends the init that would hang the firmware.
static bool sInitDoneThisBoot;
static u32 sInitsRecord[128];

u32 dsusb_initsUsed(void)
{
    dsusb_rawReadEndpointBuffer(RA_USB_INITS_EP, sInitsRecord);
    const u32* r = sInitsRecord;
    if (r[0] == RA_USB_INITS_MAGIC && r[1] == ~(u32)RA_USB_INITS_MAGIC && r[3] == ~r[2])
        return r[2];
    return 0; // all zero: no init since the cart powered up
}

// Counts the init about to be sent. False if the limit is reached or the record didn't stick.
static bool countInit(void)
{
    u32 used = dsusb_initsUsed();
    if (used >= RA_USB_INITS_LIMIT)
        return false;
    memset(sInitsRecord, 0, sizeof(sInitsRecord));
    sInitsRecord[0] = RA_USB_INITS_MAGIC;
    sInitsRecord[1] = ~(u32)RA_USB_INITS_MAGIC;
    sInitsRecord[2] = used + 1;
    sInitsRecord[3] = ~(used + 1);
    dsusb_rawWriteEndpointBuffer(RA_USB_INITS_EP, sInitsRecord);
    return dsusb_initsUsed() == used + 1;
}

bool dsusb_start(void)
{
    if (!sInitDoneThisBoot && !countInit())
        return false;
    memset(&gDsUsb, 0, sizeof(gDsUsb));
    resetDeviceState();
    usbCommand(SUB_CLEAR_EVENT_QUEUE, 0, 0, 0);
    if (!sInitDoneThisBoot)
    {
        usbCommand(SUB_INIT, 0, 0, 0); // also connects
        sInitDoneThisBoot = true;
    }
    else
    {
        usbCommand(SUB_CONNECT, 0, 0, 0);
    }
    usbCommand(SUB_INTERRUPT_DISABLE, 0, 0, 0);
    gDsUsb.started = true;
    return true;
}

void dsusb_adopt(u32 handoffFlags, const u8 lineCoding[7])
{
    memset(&gDsUsb, 0, sizeof(gDsUsb));
    resetDeviceState();
    usbCommand(SUB_INTERRUPT_DISABLE, 0, 0, 0);
    gDsUsb.configured = (handoffFlags & RA_HANDOFF_FLAG_CONFIGURED) != 0;
    gDsUsb.dtr = (handoffFlags & RA_HANDOFF_FLAG_DTR) != 0;
    sTxBusy = gDsUsb.configured && (handoffFlags & RA_HANDOFF_FLAG_TX_BUSY) != 0;
    memcpy(sLineCoding, lineCoding, sizeof(sLineCoding));
    gDsUsb.started = true;
    // sInitDoneThisBoot stays as it is: if the device doesn't answer (stale record), dsusb_start must init
    if (gDsUsb.configured && !(handoffFlags & RA_HANDOFF_FLAG_RX_ARMED))
        armRx();
}

u32 dsusb_handoffFlags(void)
{
    u32 flags = 0;
    if (gDsUsb.configured)
        flags |= RA_HANDOFF_FLAG_CONFIGURED;
    if (gDsUsb.dtr)
        flags |= RA_HANDOFF_FLAG_DTR;
    if (gDsUsb.configured && !sRxHeld)
        flags |= RA_HANDOFF_FLAG_RX_ARMED;
    if (sTxBusy)
        flags |= RA_HANDOFF_FLAG_TX_BUSY;
    return flags;
}

const u8* dsusb_lineCoding(void)
{
    return sLineCoding;
}

bool dsusb_ctrlIdle(void)
{
    return sCtrlStage == CTRL_IDLE;
}

void dsusb_stop(void)
{
    if (!gDsUsb.started)
        return;
    usbCommand(SUB_INTERRUPT_DISABLE, 0, 0, 0);
    usbCommand(SUB_DISCONNECT, 0, 0, 0);
    usbCommand(SUB_CLEAR_EVENT_QUEUE, 0, 0, 0);
    resetDeviceState();
    gDsUsb.started = false;
}

void dsusb_setConnected(bool connected)
{
    usbCommand(connected ? SUB_CONNECT : SUB_DISCONNECT, 0, 0, 0);
    if (!connected)
        resetDeviceState();
}

void dsusb_beginWindow(void)
{
    if (gDsUsb.started)
        usbCommand(SUB_INTERRUPT_ENABLE, 0, 0, 0);
}

void dsusb_endWindow(void)
{
    if (gDsUsb.started)
        usbCommand(SUB_INTERRUPT_DISABLE, 0, 0, 0);
}

u32 dsusb_process(u32 maxEvents, u32 idlePolls)
{
    if (!gDsUsb.started)
        return 0;

    u32 processed = 0;
    u32 idle = 0;
    while (processed < maxEvents && idle < idlePolls)
    {
        u32 raw = dsusb_rawGetEvent();
        if (raw == 0xFFFFFFFFu)
        {
            gDsUsb.badEvents++; // not a real event; handling it as a setup would act on garbage
            idle++;
            continue;
        }
        if ((raw & ~EVENT_LAST_FLAG) == EVENT_NONE)
        {
            idle++;
            continue;
        }
        idle = 0;
        handleEvent(raw);
        processed++;
    }
    if (processed > gDsUsb.maxEventsPerPoll)
        gDsUsb.maxEventsPerPoll = processed;
    return processed;
}

u32 dsusb_poll(u32 maxEvents, u32 idlePolls)
{
    dsusb_beginWindow();
    u32 processed = dsusb_process(maxEvents, idlePolls);
    dsusb_endWindow(); // events queued after the last read stay for the next window
    return processed;
}

void dsusb_resumeRx(void)
{
    if (sRxHeld && gDsUsb.configured && !(dsusb_rxHold && dsusb_rxHold()))
    {
        sRxHeld = false;
        armRx();
    }
}

bool dsusb_write(const void* data, u32 length)
{
    if (!gDsUsb.configured || !gDsUsb.dtr || sTxBusy || length > 512)
        return false;
    sTxBusy = true;
    writeData(EP_IN, data, length, true);
    return true;
}

bool dsusb_txBusy(void)
{
    return sTxBusy;
}

void dsusb_debugRearmRx(void)
{
    armRx();
}

void dsusb_debugClearStall(u8 ep)
{
    usbCommand(SUB_EP_CLEAR_STALL, ep, 0, 0);
}

bool dsusb_rxIsHeld(void)
{
    return sRxHeld;
}
