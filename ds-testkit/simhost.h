// The PC side of the simulated USB link: setup packets, control transfers, bulk data and the CDC port, against
// the simulated cart (simcart.h). The device under test runs one frame (one event window) per call of `frame`.
#pragma once
#include <stdint.h>
#include "simcart.h"

typedef void (*SimFrame)(void);

#define HOST_DEVICE_ADDRESS 7

// A setup packet arrives (a new setup aborts whatever EP0 was doing).
void sim_setup(uint8_t bmRequestType, uint8_t bRequest, uint16_t wValue, uint16_t wIndex, uint16_t wLength);
// The PC finishes the transfer in progress on `ep`: all bytes for IN, `length` bytes of `data` for OUT.
void sim_complete(uint8_t ep);
void sim_completeOut(uint8_t ep, const void* data, uint32_t length);

// Whole control transfers, a frame per step. In: the bytes received (at most wLength), -1 if the device stalled.
int host_controlIn(SimFrame frame, uint8_t bmRequestType, uint8_t bRequest, uint16_t wValue, uint16_t wIndex,
    uint16_t wLength, uint8_t* out);
int host_controlOut(SimFrame frame, uint8_t bmRequestType, uint8_t bRequest, uint16_t wValue, uint16_t wIndex,
    const void* data, uint16_t wLength);
int host_controlNoData(SimFrame frame, uint8_t bmRequestType, uint8_t bRequest, uint16_t wValue, uint16_t wIndex);

// What Windows does when the device appears: descriptors, address, configuration 1, line coding 115200 8N1.
// The port isn't open yet (no DTR). Fails the test if a step fails.
void host_enumerate(SimFrame frame);
// A terminal opens / closes the port: SET_CONTROL_LINE_STATE with DTR and RTS / without.
void host_openPort(SimFrame frame);
void host_closePort(SimFrame frame);

// Sends one bulk OUT transfer on 0x02 (the device must have it armed), then runs a frame.
void host_sendBulk(SimFrame frame, const void* data, uint32_t length);
// The PC reads the bulk IN transfer waiting on 0x82; NULL if there is none.
SimTransfer* host_takeIn(void);

uint32_t host_get32(const uint8_t* p);
uint16_t host_get16(const uint8_t* p);
void host_put32(uint8_t* p, uint32_t value);
void host_put16(uint8_t* p, uint16_t value);
