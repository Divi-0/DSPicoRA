#include "common.h"
#include "thumbInstructions.h"
#include "Arm7VBlankHook.h"

static const u32 sOSiIrqVBlankPattern0[] = { 0xE92D4008u, 0xE59F2038u, 0xE59F0038u, 0xE5921000u };
static const u32 sOSiIrqVBlankPattern1[] = { 0xE92D4000u, 0xE24DD004u, 0xE59F003Cu, 0xE5902060u };
static const u32 sOSiIrqVBlankPatternThumb0[] = { 0x4809B508u, 0x69024909u, 0x1C406808u, 0x2A006008u };

bool Arm7VBlankHook::Find(PatchContext& patchContext)
{
    _vblankIrqHandler = patchContext.FindPattern32(sOSiIrqVBlankPattern0, sizeof(sOSiIrqVBlankPattern0));
    if (_vblankIrqHandler)
    {
        _patchOffset = 0x3C;
        _thumb = false;
    }
    if (!_vblankIrqHandler)
    {
        _vblankIrqHandler = patchContext.FindPattern32(sOSiIrqVBlankPattern1, sizeof(sOSiIrqVBlankPattern1));
        if (_vblankIrqHandler)
        {
            _patchOffset = 0x40;
            _thumb = false;
        }
    }
    if (!_vblankIrqHandler)
    {
        _vblankIrqHandler = patchContext.FindPattern32(sOSiIrqVBlankPatternThumb0, sizeof(sOSiIrqVBlankPatternThumb0));
        if (_vblankIrqHandler)
        {
            _patchOffset = 0x20;
            _thumb = true;
        }
    }

    if (_vblankIrqHandler)
    {
        LOG_DEBUG("ARM7 OSi_IrqVBlank found at 0x%p\n", _vblankIrqHandler);
    }

    return _vblankIrqHandler != nullptr;
}

bool Arm7VBlankHook::IsThumbHandler() const
{
    // Decided from the handler's own code rather than _thumb alone: DSPicoRA saw _thumb read back as 0xF8
    // for an arm handler (Mario Party DS), which wrote a thumb hook into arm code and hung the game.
    // The thumb signature starts with push {r3, lr} (0xB508), the arm ones with stmdb sp!, {...} (0xE92D....).
    return _vblankIrqHandler && (*(const u16*)_vblankIrqHandler) == 0xB508;
}

void Arm7VBlankHook::Redirect(const void* armFunction, const void* thumbFunction) const
{
    if (!_vblankIrqHandler)
        return;

    if (IsThumbHandler())
    {
        *(u16*)((u8*)_vblankIrqHandler + _patchOffset + 0) = THUMB_LDR_PC_IMM(THUMB_R1, 0); // ldr r1,= address
        *(u16*)((u8*)_vblankIrqHandler + _patchOffset + 2) = THUMB_BX(THUMB_R1); // bx r1
        *(u32*)((u8*)_vblankIrqHandler + _patchOffset + 4) = (u32)thumbFunction; // address
    }
    else
    {
        *(u32*)((u8*)_vblankIrqHandler + _patchOffset + 0) = 0xE51FF004; // ldr pc,= address
        *(u32*)((u8*)_vblankIrqHandler + _patchOffset + 4) = (u32)armFunction; // address
    }
}
