// libnds and libfat for the Connect App's unit tests, see fake/nds.h.
#include <nds.h>
#include <fat.h>
#include <nds/arm9/dldi.h>

vu16 gFakeExmemcnt = ARM7_OWNS_CARD;
u32 gFakeKeysNextFrame;
u32 gFakeVblanks;
bool gFakeFatMounts = true;

static u32 sKeysDown;

void swiWaitForVBlank(void)
{
    gFakeVblanks++;
}

void scanKeys(void)
{
    sKeysDown = gFakeKeysNextFrame;
    gFakeKeysNextFrame = 0;
}

u32 keysDown(void)
{
    return sKeysDown;
}

bool fatInitDefault(void)
{
    return gFakeFatMounts;
}

void dldiSetMode(int mode)
{
    (void)mode;
}
