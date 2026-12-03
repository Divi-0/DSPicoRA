#include <string.h>
#include <nds.h>
#include <nds/arm9/dldi.h>
#include "picoLoader7.h"
#include "ra_protocol.h"
#include "boot.h"

#include "loader9_bin.h"
#include "loader7_bin.h"

#define BOOT_FIFO       FIFO_USER_01
#define BOOT_MESSAGE    0x50494C44u // "PILD", must match arm7/source/main.c

typedef void (*entry_t)(void);

// VRAM ignores 8-bit writes: everything goes in halfwords.
static void copy16(void* dst, const void* src, u32 bytes)
{
    vu16* d = dst;
    const u8* s = src;
    for (u32 i = 0; i < bytes; i += 2)
        *d++ = (u16)(s[i] | (i + 1 < bytes ? s[i + 1] << 8 : 0));
}

void boot_launcherInRaMode(void)
{
    static pload_params_t params;
    static char launcherPath[256];
    memset(&params, 0, sizeof(params));
    strcpy(params.romPath, RA_LAUNCHER_PATH);
    strcpy(params.arguments, RA_LAUNCHER_PATH); // argv[0]: Pico Launcher passes it on as its own path
    params.argumentsLength = strlen(RA_LAUNCHER_PATH) + 1;
    strcpy(launcherPath, RA_LAUNCHER_PATH);

    vramSetBankA(VRAM_A_LCD);
    vramSetBankC(VRAM_C_LCD);
    vramSetBankD(VRAM_D_LCD);
    copy16((void*)0x06800000, loader9_bin, loader9_bin_size);
    copy16((void*)0x06840000, loader7_bin, loader7_bin_size);

    pload_header7_t* header = (pload_header7_t*)0x06840000;
    header->bootDrive = PLOAD_BOOT_DRIVE_DLDI;
    // our own DLDI driver (Pico Loader patched it in when it started this app); the loader copies it at its start
    header->dldiDriver = (void*)io_dldi_data;
    copy16(&header->loadParams, &params, sizeof(params));
    if (header->apiVersion >= 2)
        copy16(&header->v2.launcherPath, launcherPath, sizeof(launcherPath));
    if (header->apiVersion >= 3)
        header->v3.cheats = NULL;

    DC_FlushAll();
    vramSetBankC(VRAM_C_ARM7_0x06000000);
    vramSetBankD(VRAM_D_ARM7_0x06020000);
    fifoSendValue32(BOOT_FIFO, BOOT_MESSAGE);

    REG_IME = 0;
    for (int i = 0; i < 4; i++)
        DMA_CR(i) = 0;
    DC_FlushAll();
    DC_InvalidateAll();
    IC_InvalidateAll();
    ((entry_t)0x06800000)();
    for (;;)
        ;
}
