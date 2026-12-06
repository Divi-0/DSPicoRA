#include "common.h"
#include <string.h>
#include "cache.h"
#include "patches/PatchContext.h"
#include "RaUsbTrampolineCode.h"
#include "RaUsbStubPatch.h"
#include "patches/platform/dspico/DSPicoReadSdSectorsPatchCode.h"
#include "patches/platform/dspico/DSPicoWriteSdSectorsPatchCode.h"
#include "ra_protocol.h"

#ifdef PICO_RA_STOCK

// Blob layout: see rausb/pack.py
struct rausb_blob_header_t
{
    u32 magic;
    u32 version;
    u32 imageSize;
    u32 bssSize;
    u32 entryOffset;
    u32 paramsOffset;
    u32 relocCount;
    u32 entryMinOffset;
    u32 hotSize;
};

// Relocation words (pack.py): which part holds the word, which part's load address it gets
#define RAUSB_RELOC_IN_HOT      0x80000000u
#define RAUSB_RELOC_HOT_BASE    0x40000000u
#define RAUSB_RELOC_OFFSET      0x3FFFFFFFu

u32 gRaUsbRomHash[5];
u32 gRaArm7PatchSpaceExtra;

// Must match rausb_params_t in pico-loader/src/rausb/rausb.c
struct rausb_params_t
{
    u32 magic;
    u32 cardLock;
    u32 gameCode;
    u32 latencyClocks;
    u32 maxEventsPerFrame;
    u32 mode;
    u32 trampSkipsPtr;
    u32 sdBusy;
    u32 romHashValid;
    u32 romHash[4];
    u32 handoff;
    u32 lineCoding[2];
    u32 cheatsOff;
};

#define RAUSB_BLOB_MAGIC    0x42535552 // "RUSB"
#define RAUSB_BLOB_VERSION  3 // v3 adds the hot path, placed apart from the image
#define RAUSB_PARAMS_MAGIC  0x33505552 // "RUP3": layout with the hand-over
#define RAUSB_HANDOFF_VALID 0x80000000u

// Diagnostic modes, chosen by a button held while the game loads (see rausb.c)
#define RAUSB_MODE_NORMAL       0
#define RAUSB_MODE_MIN_ENTRY    1 // L
#define RAUSB_MODE_RETURN       2 // R
#define RAUSB_MODE_NO_USB       3 // Down

#define REG_KEYINPUT    (*(vu16*)0x04000130)
#define KEY_RIGHT_SHOULDER  (1 << 8)
#define KEY_LEFT_SHOULDER   (1 << 9)
#define KEY_DOWN_ARROW      (1 << 7)

// Loader-side black box: the same record slot the stub uses (firmware buffer of endpoint 0x8F, written
// with E9 without starting a transfer; the USB test ROM reads it after a DS restart). Stage 100 + mode
// marks a record from the loader. Written while the arm7 loader waits for us, so the card bus is idle.
#define DEBUG_MAGIC 0x47424452 // "RDBG"

// One 512-byte transfer between the arm9 and a firmware endpoint buffer: E9 (write, no USB transfer started)
// or EA (read). Only while the arm7 loader waits for us, so the card bus is idle. Words past `words` are
// written as zeros / dropped.
static void endpointBufferTransfer(u8 ep, bool write, u32* data, u32 words)
{
    vu16& exmemcnt = *(vu16*)0x04000204;
    vu8& auxspicntHi = *(vu8*)0x040001A1;
    vu32& romctrl = *(vu32*)0x040001A4;
    vu8* command = (vu8*)0x040001A8;
    vu32& cardData = *(vu32*)0x04100010;

    u16 oldExmemcnt = exmemcnt;
    exmemcnt = oldExmemcnt & ~0x0800; // slot-1 to the arm9
    while (romctrl & 0x80000000)
        ;
    u8 oldAux = auxspicntHi;
    auxspicntHi = 0x80;
    const u8 writeCmd[8] = { 0xE9, 0, ep, 0, 0, 0, 2, 0 }; // 512 bytes into the buffer, no transfer
    const u8 readCmd[8] = { 0xEA, 0, ep, 0, 0, 0, 0, 0 };
    const u8* cmd = write ? writeCmd : readCmd;
    for (int i = 0; i < 8; i++)
        command[i] = cmd[i];
    // with the latency the firmware needs for E9 / EA (it answers after the 2nd command word)
    romctrl = (write ? 0xE1486000 : 0xA1444000) | 0x100;
    u32 index = 0;
    for (;;)
    {
        u32 ctrl = romctrl;
        if (ctrl & 0x00800000)
        {
            if (write)
                cardData = index < words ? data[index] : 0;
            else
            {
                u32 word = cardData;
                if (index < words)
                    data[index] = word;
            }
            index++;
        }
        if (!(ctrl & 0x80000000))
            break;
    }
    auxspicntHi = oldAux;
    exmemcnt = oldExmemcnt;
}

static void writeLoaderDebugRecord(const u32* record)
{
    endpointBufferTransfer(0x8F, true, (u32*)record, 128);
}

u32 RaUsbStubPatch::TakeHandoff(u32 lineCoding[2])
{
    u32 record[RA_HANDOFF_SIZE / 4];
    endpointBufferTransfer(RA_HANDOFF_EP, false, record, RA_HANDOFF_SIZE / 4);
    u32 sum = 0;
    for (u32 i = 0; i < RA_HANDOFF_OFS_SUM / 4; i++)
        sum += record[i];
    bool valid = record[RA_HANDOFF_OFS_MAGIC / 4] == RA_HANDOFF_MAGIC &&
        record[RA_HANDOFF_OFS_CHECK / 4] == ~(u32)RA_HANDOFF_MAGIC &&
        (record[RA_HANDOFF_OFS_VERSION / 4] & 0xFFFF) == 1 &&
        record[RA_HANDOFF_OFS_SUM / 4] == sum;
    if (!valid)
        return 0;
    // consume it: one record arms one game start
    u32 zero[RA_HANDOFF_SIZE / 4] = { };
    endpointBufferTransfer(RA_HANDOFF_EP, true, zero, RA_HANDOFF_SIZE / 4);
    lineCoding[0] = record[RA_HANDOFF_OFS_LINE_CODING / 4];
    lineCoding[1] = record[RA_HANDOFF_OFS_LINE_CODING / 4 + 1];
    return RAUSB_HANDOFF_VALID | (record[RA_HANDOFF_OFS_FLAGS / 4] >> 16);
}

extern "C" const u8 rausb_blob[];
extern "C" const u8 rausb_blob_end[];

static const rausb_blob_header_t* getHeader()
{
    auto header = (const rausb_blob_header_t*)rausb_blob;
    if (header->magic != RAUSB_BLOB_MAGIC || header->version != RAUSB_BLOB_VERSION)
        return nullptr;
    return header;
}

static u32 getDiagnosticMode()
{
    u16 pressed = ~REG_KEYINPUT;
    if (pressed & KEY_LEFT_SHOULDER)
        return RAUSB_MODE_MIN_ENTRY;
    if (pressed & KEY_RIGHT_SHOULDER)
        return RAUSB_MODE_RETURN;
    if (pressed & KEY_DOWN_ARROW)
        return RAUSB_MODE_NO_USB;
    return RAUSB_MODE_NORMAL;
}

u32 RaUsbStubPatch::GetReservedSize()
{
    auto header = getHeader();
    if (!header)
        return 0;
    // with room for the hot path behind the bss, in case the arm7 patch space has none left
    return (header->imageSize + header->bssSize + header->hotSize + 31) & ~31;
}

u32 RaUsbStubPatch::GetHotRoom()
{
    auto header = getHeader();
    return header ? (header->hotSize + 31) & ~31 : 0;
}

static u8 sThumbAtFind = 0xEE, sThumbAtApply = 0xEE;

bool RaUsbStubPatch::FindPatchTarget(PatchContext& patchContext)
{
    if (!getHeader())
    {
        LOG_WARNING("DSPicoRA: stub blob is invalid, not installed\n");
        return true;
    }
    if (!_vblankHook.Find(patchContext))
    {
        // Not fatal: the game runs normally, it just has no achievements.
        LOG_WARNING("DSPicoRA: OSi_IrqVBlank not found, stub not installed\n");
    }
    sThumbAtFind = *((const u8*)&_vblankHook + 8); // diagnostics: who overwrites _thumb?
    return true;
}

void RaUsbStubPatch::ApplyPatch(PatchContext& patchContext)
{
    sThumbAtApply = *((const u8*)&_vblankHook + 8);
    auto header = getHeader();
    if (!header || !_vblankHook.IsFound())
        return;

    const u8* image = rausb_blob + sizeof(rausb_blob_header_t);
    const u8* hotImage = image + header->imageSize;
    const u32* relocs = (const u32*)(hotImage + header->hotSize);
    if ((const u8*)(relocs + header->relocCount) > rausb_blob_end)
    {
        LOG_WARNING("DSPicoRA: stub blob is truncated, not installed\n");
        return;
    }

    u8* target = (u8*)_target;
    memcpy(target, image, header->imageSize);
    memset(target + header->imageSize, 0, header->bssSize);
    auto params = (rausb_params_t*)(target + header->paramsOffset);
    if (params->magic != RAUSB_PARAMS_MAGIC)
    {
        LOG_WARNING("DSPicoRA: stub parameters not found, not installed\n");
        return;
    }
    u16 keys = REG_KEYINPUT;
    params->mode = getDiagnosticMode();
    const void* entry = target + (params->mode == RAUSB_MODE_MIN_ENTRY ? header->entryMinOffset : header->entryOffset);

#ifndef RAUSB_NO_HOOK
    // The hook goes to a small trampoline in the arm7 patch space (wram, where the cheat engine runs from),
    // which calls the stub only while it still looks intact. Allocated before the hot path, which takes what's
    // left: running out of patch space is fatal for the trampoline, not for the hot path.
    auto trampoline = patchContext.GetPatchCodeCollection().AddUniquePatchCode<RaUsbTrampolineCode>
    (
        patchContext.GetPatchHeap(),
        &params->magic, RAUSB_PARAMS_MAGIC,
        entry, *(const u32*)entry,
        entry
    );
#endif

    // The hot path (the stub's per-frame copy loops, ARM code): into the arm7 patch space, which is in wram
    // unless the game's arena had no room for it, else behind the stub's bss (reserved by GetReservedSize).
    u8* hot = header->hotSize ? (u8*)patchContext.GetPatchHeap().TryAlloc(header->hotSize) : nullptr;
    bool hotInPatchSpace = hot && ((u32)hot & 3) == 0;
    if (!hotInPatchSpace)
        hot = target + header->imageSize + header->bssSize;
    memcpy(hot, hotImage, header->hotSize);

    for (u32 i = 0; i < header->relocCount; i++)
    {
        u32 reloc = relocs[i];
        u8* part = (reloc & RAUSB_RELOC_IN_HOT) ? hot : target;
        *(u32*)(part + (reloc & RAUSB_RELOC_OFFSET)) += (u32)((reloc & RAUSB_RELOC_HOT_BASE) ? hot : target);
    }

    params->cardLock = (u32)_sdkCardLock;
    params->handoff = _handoff;
    params->lineCoding[0] = _lineCoding[0];
    params->lineCoding[1] = _lineCoding[1];
    params->cheatsOff = _cheatsOff;
    params->gameCode = _gameCode;
    params->romHashValid = gRaUsbRomHash[0];
    for (int i = 0; i < 4; i++)
        params->romHash[i] = gRaUsbRomHash[1 + i];
    LOG_DEBUG("DSPicoRA: stub hot path at 0x%p (%u B, %s)\n", hot, header->hotSize,
        hotInPatchSpace ? "arm7 patch space" : "main memory");

#ifdef RAUSB_NO_HOOK
    // diagnostic build: memory reserved and stub copied, but never called
    LOG_DEBUG("DSPicoRA: RAUSB_NO_HOOK, hook not installed\n");
    (void)entry;
    (void)keys;
    return;
#else
    params->trampSkipsPtr = (u32)trampoline->GetSkipCounter();
    // The DSpico SD routines (save access) mark themselves busy here; they are copied to their
    // target after all patches are applied, so the address still makes it into their literals.
    dspico_readsdsectors_busyFlagAddress = (u32)&params->sdBusy;
    dspico_writesdsectors_busyFlagAddress = (u32)&params->sdBusy;
    const void* hookTarget = trampoline->GetEntryFunction();
    _vblankHook.Redirect(hookTarget, hookTarget); // arm code; the thumb hook switches state through bx

    // Loader black box. Slots chosen so the USB test ROM's BLACKBOX line shows them:
    // stage=100+mode, params=target, vblanks=entry, skipOwner=hook location, skipLock=thumb,
    // skipHost=image size, windows=relocs, events=KEYINPUT, setups=arena lo (none: 0),
    // state=word at entry, seq=hook word 0, maxWinLines=hook word 1, list=image checksum ok (1/0),
    // last=first 4 words at the target; word 18 = hot path address, 19 = its size (bit 31: in the patch space)
    static u32 record[128];
    memset(record, 0, sizeof(record));
    const u32* hook = (const u32*)((u32)_vblankHook.GetPatchLocation() & ~3);
    u32 mismatches = 0;
    for (u32 i = 0; i < header->imageSize / 4; i++)
    {
        u32 expected = ((const u32*)image)[i];
        for (u32 r = 0; r < header->relocCount; r++)
        {
            if ((relocs[r] & ~RAUSB_RELOC_HOT_BASE) == i * 4)
                expected += (u32)((relocs[r] & RAUSB_RELOC_HOT_BASE) ? hot : target);
        }
        if (((const u32*)target)[i] != expected && i * 4 != header->paramsOffset + 4 &&
            i * 4 != header->paramsOffset + 8 && i * 4 != header->paramsOffset + 20 &&
            i * 4 != header->paramsOffset + 24)
            mismatches++;
    }
    record[0] = DEBUG_MAGIC;
    record[1] = 2;
    record[2] = (u32)target;
    record[3] = (u32)entry;
    record[4] = (u32)_vblankHook.GetPatchLocation();
    // skipLock= : _thumb after Find | at Apply start << 8 | now << 16 | handler is thumb << 24
    record[5] = sThumbAtFind | (sThumbAtApply << 8) | (*((const u8*)&_vblankHook + 8) << 16) |
        (_vblankHook.IsThumbHandler() << 24);
    record[6] = header->imageSize;
    record[7] = header->relocCount;
    record[8] = keys;
    record[9] = (u32)hookTarget; // shown as setups= (decimal)
    record[10] = 100 + params->mode;
    record[11] = *(const u32*)entry;
    record[12] = hook[0];
    record[13] = (u32)this; // shown as maxWinLines= (decimal)
    record[14] = 1;
    record[15] = _gameCode;
    record[16] = (u32)_sdkCardLock;
    record[17] = mismatches == 0 ? 1 : 0x10000 | mismatches;
    record[18] = (u32)hot;
    record[19] = header->hotSize | (hotInPatchSpace ? 0x80000000 : 0);
    for (int i = 0; i < 4; i++)
        record[24 + i] = ((const u32*)target)[i];
    dc_flushAll();
    writeLoaderDebugRecord(record);
    LOG_DEBUG("DSPicoRA usb stub at 0x%p (%u B), mode %u, card lock at 0x%p\n", entry,
        header->imageSize + header->bssSize, params->mode, _sdkCardLock);
#endif
}

#endif
