// Raw DSpico card commands from the ARM9, for the stock-firmware USB test.
// Settings values are the ones Pico Loader's DSpico SD patches use (unscrambled game mode).
#pragma once
#include <nds/ndstypes.h>

#define CARD_SETTINGS_NONE      0xA0406000u // no payload
#define CARD_SETTINGS_READ_4    0xA7446000u // 4 byte reply
#define CARD_SETTINGS_READ_512  0xA1444000u // 512 byte reply
#define CARD_SETTINGS_WRITE_512 0xE1486000u // 512 byte payload DS -> cart

// ROMCTRL bits 0-12: delay between the command and the data, in transfer clocks (no clock pulses
// are output, bit 28 is clear). The SD commands don't need it because the firmware prepares their
// reply after the first command word. The USB commands EB (and the payload of E9) are only handled
// after the second command word, so the firmware needs time before the DS clocks data.
#define CARD_LATENCY(clocks)    ((u32)(clocks) & 0x1FFFu)

// cmd: the 8 command bytes in bus order (cmd[0] is the command id)
void card_cmdNone(const u8 cmd[8], u32 settings);
u32 card_cmdRead4(const u8 cmd[8], u32 settings);
void card_cmdRead512(const u8 cmd[8], u32* dst, u32 settings);
void card_cmdWrite512(const u8 cmd[8], const u32* src, u32 settings);

// Busy wait, ARM9, uses timer 3.
void card_delayUs(u32 us);
