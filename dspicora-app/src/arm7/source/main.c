// DSPicoRA Connect App, ARM7: the usual libnds services, plus the jump into the RA Pico Loader once the ARM9
// has put it in VRAM (arm9/source/boot.c). Same handover as Pico Launcher's arm7 (picoLoaderBootstrap.cpp):
// the loader's ARM7 half is in VRAM C, mapped to the ARM7 at 0x06000000, and its header starts with the entry point.

#include <nds.h>

#define BOOT_FIFO       FIFO_USER_01
#define BOOT_MESSAGE    0x50494C44u // "PILD", must match boot.c

typedef void (*entry_t)(void);

static volatile bool sStartLoader;

static void bootMessageHandler(u32 value, void* userdata)
{
    (void)userdata;
    if (value == BOOT_MESSAGE)
        sStartLoader = true;
}

static void vblankHandler(void)
{
    inputGetAndSend();
}

int main(int argc, char** argv)
{
    (void)argc;
    (void)argv;
    enableSound();
    readUserSettings();
    ledBlink(LED_ALWAYS_ON);
    touchInit();
    irqInit();
    irqSet(IRQ_VBLANK, vblankHandler);
    fifoInit();
    installSoundFIFO();
    installSystemFIFO();
    initClockIRQTimer(3);
    fifoSetValue32Handler(BOOT_FIFO, bootMessageHandler, NULL);
    irqEnable(IRQ_VBLANK);

    while (!sStartLoader)
        swiWaitForVBlank();

    REG_IME = 0;
    REG_IE = 0;
    REG_IF = ~0u;
    REG_SOUNDCNT = 0;
    entry_t entry = *(entry_t*)0x06000000; // pload_header7_t.entryPoint
    entry();
    for (;;)
        ;
}
