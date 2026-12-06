// The DS card registers for the stub's unit tests (rausb_host_regs.h), on top of the simulated cart.
//
// The stub drives a transfer like the hardware wants it: wait until ROMCTRL isn't busy, write the 8 command
// bytes, write ROMCTRL (busy bit set), then read ROMCTRL in a loop, moving one data word each time it shows
// DATA_READY, until busy clears. Every ROMCTRL access goes through simregs_romctrl, which advances the transfer:
// a busy bit it didn't set itself means the code just started one.
#include <string.h>
#include "rausb_host_regs.h"
#include "simcart.h"

#define ROMCTRL_BUSY        0x80000000u
#define ROMCTRL_DATA_READY  0x00800000u
#define ROMCTRL_WRITE       0x40000000u

volatile uint32_t gSimCardCommand[2];
volatile uint8_t gSimAuxSpiCntHi;
volatile uint32_t gSimIf;
volatile uint16_t gSimTimerL[4];
volatile uint16_t gSimTimerH[4];
int gSimGameCardBusy;

static struct
{
    uint32_t ctrl;      // the register as the code sees it
    uint32_t data;      // the data register
    int active;         // a transfer is running
    int write;
    int dataShown;      // the last ROMCTRL read showed DATA_READY
    uint8_t cmd[8];
    uint32_t settings, words, index;
    uint32_t buffer[128];
} sBus;

static uint32_t sGameBusy;
static uint16_t sLine;

volatile uint32_t* simregs_romctrl(void)
{
    if (gSimGameCardBusy)
    {
        sGameBusy = ROMCTRL_BUSY;
        return &sGameBusy;
    }
    if (sBus.active && sBus.dataShown)
    {
        // the code had its chance at the data register
        if (sBus.write)
            sBus.buffer[sBus.index] = sBus.data;
        sBus.index++;
        sBus.dataShown = 0;
    }
    else if (!sBus.active && (sBus.ctrl & ROMCTRL_BUSY))
    {
        // ROMCTRL was written with the busy bit: a new transfer
        sBus.active = 1;
        sBus.settings = sBus.ctrl;
        sBus.write = (sBus.settings & ROMCTRL_WRITE) != 0;
        sBus.words = simcart_words(sBus.settings);
        sBus.index = 0;
        for (int i = 0; i < 8; i++)
            sBus.cmd[i] = (uint8_t)(gSimCardCommand[i / 4] >> (8 * (i % 4)));
        memset(sBus.buffer, 0, sizeof(sBus.buffer));
        if (!sBus.write)
            simcart_transfer(sBus.cmd, sBus.settings, sBus.buffer, sBus.words);
    }
    if (sBus.active)
    {
        if (sBus.index < sBus.words)
        {
            sBus.ctrl = sBus.settings | ROMCTRL_BUSY | ROMCTRL_DATA_READY;
            sBus.data = sBus.write ? 0 : sBus.buffer[sBus.index];
            sBus.dataShown = 1;
        }
        else
        {
            if (sBus.write)
                simcart_transfer(sBus.cmd, sBus.settings, sBus.buffer, sBus.words);
            sBus.active = 0;
            sBus.ctrl = sBus.settings & ~(ROMCTRL_BUSY | ROMCTRL_DATA_READY);
        }
    }
    return &sBus.ctrl;
}

volatile uint32_t* simregs_cardData(void)
{
    return &sBus.data;
}

void simregs_checkAligned(const volatile void* a, const volatile void* b, uint32_t size)
{
    if ((((uintptr_t)a | (uintptr_t)b) & (size - 1)) != 0)
        simcart_fault(0, "%u-byte access at %p / %p isn't aligned", size, (const void*)a, (const void*)b);
}

uint16_t simregs_vcount(void)
{
    sLine = (uint16_t)((sLine + 1) % 263);
    return sLine;
}
