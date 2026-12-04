// The Connect App's card layer (dspicora-app card.h) on the simulated cart. The app's card.c is register code
// like the stub's, which runs against the simulated registers in the stub's tests.
#include <string.h>
#include "card.h"
#include "simcart.h"

void card_cmdNone(const u8 cmd[8], u32 settings)
{
    simcart_transfer(cmd, settings, NULL, 0);
}

u32 card_cmdRead4(const u8 cmd[8], u32 settings)
{
    u32 value = 0;
    simcart_transfer(cmd, settings, &value, 1);
    return value;
}

void card_cmdRead512(const u8 cmd[8], u32* dst, u32 settings)
{
    simcart_transfer(cmd, settings, dst, 128);
}

void card_cmdWrite512(const u8 cmd[8], const u32* src, u32 settings)
{
    u32 copy[128];
    memcpy(copy, src, sizeof(copy));
    simcart_transfer(cmd, settings, copy, 128);
}

void card_delayUs(u32 us)
{
    gSim.delayUs += us;
}
