// The PC side of the simulated USB link, see simhost.h.
#include <string.h>
#include "simhost.h"
#include "unit.h"

#define MAX_ROUNDS 32 // frames a control transfer may take

void sim_setup(uint8_t bmRequestType, uint8_t bRequest, uint16_t wValue, uint16_t wIndex, uint16_t wLength)
{
    // tinyusb drops what EP0 was doing when a setup packet arrives
    gSim.active[0x00] = NULL;
    gSim.active[0x80] = NULL;
    // the firmware's 64-bit setup event (dspico-firmware src/usbEventQueue.h), as the DS code decodes it
    uint32_t word0 = SIM_EVENT_SETUP | ((uint32_t)(bmRequestType >> 7) << 29) | ((uint32_t)(wLength & 0x1FFF) << 16) |
        wIndex;
    uint32_t word1 = ((uint32_t)(bmRequestType & 0x7F) << 24) | ((uint32_t)bRequest << 16) | wValue;
    sim_event(word0);
    sim_event(word1);
}

void sim_complete(uint8_t ep)
{
    SimTransfer* t = gSim.active[ep];
    if (!t)
        FAIL("the host completes a transfer on 0x%02X, but the device started none", ep);
    gSim.active[ep] = NULL;
    sim_event(SIM_EVENT_XFER | (t->length << 8) | ep);
}

void sim_completeOut(uint8_t ep, const void* data, uint32_t length)
{
    SimTransfer* t = gSim.active[ep];
    if (!t)
        FAIL("the host sends on 0x%02X, but the device isn't receiving", ep);
    if (length > t->length)
        FAIL("the host sends %u bytes on 0x%02X, the device asked for %u", length, ep, t->length);
    memcpy(sim_buffer(ep, t->buffer), data, length);
    gSim.active[ep] = NULL;
    sim_event(SIM_EVENT_XFER | (length << 8) | ep);
}

static int ep0Stalls(void)
{
    return gSim.stalls[0x00] + gSim.stalls[0x80];
}

int host_controlIn(SimFrame frame, uint8_t bmRequestType, uint8_t bRequest, uint16_t wValue, uint16_t wIndex,
    uint16_t wLength, uint8_t* out)
{
    int stalls = ep0Stalls();
    uint32_t received = 0;
    sim_setup(bmRequestType, bRequest, wValue, wIndex, wLength);
    for (int round = 0; round < MAX_ROUNDS; round++)
    {
        frame();
        if (ep0Stalls() != stalls)
            return -1;
        SimTransfer* in = gSim.active[0x80];
        if (in)
        {
            if (received + in->length > wLength)
                FAIL("the device sends %u bytes for a request of %u", received + in->length, wLength);
            memcpy(out + received, in->data, in->length);
            received += in->length;
            sim_complete(0x80);
            continue;
        }
        SimTransfer* status = gSim.active[0x00];
        if (status)
        {
            if (status->length != 0)
                FAIL("the device expects %u bytes in the status stage", status->length);
            sim_complete(0x00);
            frame();
            return (int)received;
        }
    }
    FAIL("control IN request %02X %02X didn't finish", bmRequestType, bRequest);
}

int host_controlOut(SimFrame frame, uint8_t bmRequestType, uint8_t bRequest, uint16_t wValue, uint16_t wIndex,
    const void* data, uint16_t wLength)
{
    int stalls = ep0Stalls();
    int sent = 0;
    sim_setup(bmRequestType, bRequest, wValue, wIndex, wLength);
    for (int round = 0; round < MAX_ROUNDS; round++)
    {
        frame();
        if (ep0Stalls() != stalls)
            return -1;
        if (!sent && gSim.active[0x00])
        {
            sim_completeOut(0x00, data, wLength);
            sent = 1;
            continue;
        }
        SimTransfer* status = gSim.active[0x80];
        if (sent && status)
        {
            if (status->length != 0)
                FAIL("the device sends %u bytes in the status stage", status->length);
            sim_complete(0x80);
            frame();
            return 0;
        }
    }
    FAIL("control OUT request %02X %02X didn't finish", bmRequestType, bRequest);
}

int host_controlNoData(SimFrame frame, uint8_t bmRequestType, uint8_t bRequest, uint16_t wValue, uint16_t wIndex)
{
    int stalls = ep0Stalls();
    sim_setup(bmRequestType, bRequest, wValue, wIndex, 0);
    for (int round = 0; round < MAX_ROUNDS; round++)
    {
        frame();
        if (ep0Stalls() != stalls)
            return -1;
        SimTransfer* status = gSim.active[0x80];
        if (status)
        {
            if (status->length != 0)
                FAIL("the device sends %u bytes in the status stage", status->length);
            sim_complete(0x80);
            frame();
            return 0;
        }
    }
    FAIL("control request %02X %02X didn't finish", bmRequestType, bRequest);
}

void host_enumerate(SimFrame frame)
{
    static const uint8_t lineCoding[7] = { 0x00, 0xC2, 0x01, 0x00, 0, 0, 8 }; // 115200 8N1
    uint8_t buffer[256];
    if (host_controlIn(frame, 0x80, 6, 0x0100, 0, 64, buffer) != 18)
        FAIL("enumeration: device descriptor");
    if (host_controlNoData(frame, 0x00, 5, HOST_DEVICE_ADDRESS, 0) != 0)
        FAIL("enumeration: SET_ADDRESS");
    if (host_controlIn(frame, 0x80, 6, 0x0200, 0, 9, buffer) != 9)
        FAIL("enumeration: configuration descriptor header");
    if (host_controlIn(frame, 0x80, 6, 0x0200, 0, 255, buffer) != buffer[2])
        FAIL("enumeration: configuration descriptor");
    if (host_controlNoData(frame, 0x00, 9, 1, 0) != 0)
        FAIL("enumeration: SET_CONFIGURATION");
    if (host_controlOut(frame, 0x21, 0x20, 0, 0, lineCoding, sizeof(lineCoding)) != 0)
        FAIL("enumeration: SET_LINE_CODING");
}

void host_openPort(SimFrame frame)
{
    if (host_controlNoData(frame, 0x21, 0x22, 3, 0) != 0)
        FAIL("SET_CONTROL_LINE_STATE (DTR on)");
}

void host_closePort(SimFrame frame)
{
    if (host_controlNoData(frame, 0x21, 0x22, 0, 0) != 0)
        FAIL("SET_CONTROL_LINE_STATE (DTR off)");
}

void host_sendBulk(SimFrame frame, const void* data, uint32_t length)
{
    if (!gSim.active[0x02])
        FAIL("the host sends %u bytes, but the device has no OUT transfer on 0x02", length);
    sim_completeOut(0x02, data, length);
    frame();
}

SimTransfer* host_takeIn(void)
{
    SimTransfer* t = gSim.active[0x82];
    if (t)
        sim_complete(0x82);
    return t;
}

uint32_t host_get32(const uint8_t* p)
{
    return p[0] | (p[1] << 8) | (p[2] << 16) | ((uint32_t)p[3] << 24);
}

uint16_t host_get16(const uint8_t* p)
{
    return (uint16_t)(p[0] | (p[1] << 8));
}

void host_put32(uint8_t* p, uint32_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
    p[2] = (uint8_t)(value >> 16);
    p[3] = (uint8_t)(value >> 24);
}

void host_put16(uint8_t* p, uint16_t value)
{
    p[0] = (uint8_t)value;
    p[1] = (uint8_t)(value >> 8);
}
