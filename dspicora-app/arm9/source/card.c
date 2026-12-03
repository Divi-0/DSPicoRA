#include <nds.h>
#include "card.h"

#define REG_AUXSPICNT_HI    (*(vu8*)0x040001A1)
#define REG_ROMCTRL_RAW     (*(vu32*)0x040001A4)
#define CARD_COMMAND_BYTES  ((vu8*)0x040001A8)
#define REG_CARD_DATA       (*(vu32*)0x04100010)
#define ROMCTRL_BUSY        0x80000000u
#define ROMCTRL_DATA_READY  0x00800000u

static void start(const u8 cmd[8], u32 settings)
{
    while (REG_ROMCTRL_RAW & ROMCTRL_BUSY)
        ;
    REG_AUXSPICNT_HI = 0x80; // slot enabled, ROM mode, no card transfer interrupt
    for (int i = 0; i < 8; i++)
        CARD_COMMAND_BYTES[i] = cmd[i];
    REG_ROMCTRL_RAW = settings;
}

void card_cmdNone(const u8 cmd[8], u32 settings)
{
    start(cmd, settings);
    while (REG_ROMCTRL_RAW & ROMCTRL_BUSY)
        ;
}

u32 card_cmdRead4(const u8 cmd[8], u32 settings)
{
    u32 value = 0;
    start(cmd, settings);
    for (;;)
    {
        u32 ctrl = REG_ROMCTRL_RAW;
        if (ctrl & ROMCTRL_DATA_READY)
            value = REG_CARD_DATA;
        if (!(ctrl & ROMCTRL_BUSY))
            break;
    }
    return value;
}

void card_cmdRead512(const u8 cmd[8], u32* dst, u32 settings)
{
    u32* end = dst + 128;
    start(cmd, settings);
    for (;;)
    {
        u32 ctrl = REG_ROMCTRL_RAW;
        if (ctrl & ROMCTRL_DATA_READY)
        {
            u32 word = REG_CARD_DATA;
            if (dst < end)
                *dst++ = word;
        }
        if (!(ctrl & ROMCTRL_BUSY))
            break;
    }
}

void card_cmdWrite512(const u8 cmd[8], const u32* src, u32 settings)
{
    const u32* end = src + 128;
    start(cmd, settings);
    for (;;)
    {
        u32 ctrl = REG_ROMCTRL_RAW;
        if (ctrl & ROMCTRL_DATA_READY)
            REG_CARD_DATA = src < end ? *src++ : 0;
        if (!(ctrl & ROMCTRL_BUSY))
            break;
    }
}

void card_delayUs(u32 us)
{
    // timer 3 at 33.51 MHz / 64 = 523.7 kHz, about 1.91 us per tick
    while (us > 0)
    {
        u32 chunk = us > 100000 ? 100000 : us;
        u32 ticks = (chunk * 524 + 999) / 1000;
        TIMER3_CR = 0;
        TIMER3_DATA = 0;
        TIMER3_CR = TIMER_ENABLE | TIMER_DIV_64;
        while (TIMER3_DATA < ticks)
            ;
        TIMER3_CR = 0;
        us -= chunk;
    }
}
