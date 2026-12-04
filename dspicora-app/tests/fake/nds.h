// The few libnds parts the Connect App's sources use, for their unit tests on a PC (fake_nds.c).
#pragma once
#include <nds/ndstypes.h>

extern vu16 gFakeExmemcnt;
#define REG_EXMEMCNT    gFakeExmemcnt
#define ARM7_OWNS_CARD  (1 << 11)

#define KEY_A           (1 << 0)
#define KEY_B           (1 << 1)

void swiWaitForVBlank(void);
void scanKeys(void);
u32 keysDown(void);

// test side: keys pressed in the next frame, VBlanks waited for
extern u32 gFakeKeysNextFrame;
extern u32 gFakeVblanks;
