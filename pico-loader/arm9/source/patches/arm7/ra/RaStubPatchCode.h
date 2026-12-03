#pragma once
#include "sections.h"
#include "patches/PatchCode.h"

DEFINE_SECTION_SYMBOLS(patch_rastub);

extern "C" void rastub_entry(void);

extern u32 rastub_lockPtr;
extern u32 rastub_packetPtr;
extern u32 rastub_watchPtr;
extern u32 rastub_gameCode;

/// @brief The DSPicoRA stub (arm code) that runs once per frame from the arm7 vblank handler.
class RaStubPatchCode : public PatchCode
{
public:
    RaStubPatchCode(PatchHeap& patchHeap, const void* sdkCardLock, void* packetBuffer,
        void* watchListBuffer, u32 gameCode)
        : PatchCode(SECTION_START(patch_rastub), SECTION_SIZE(patch_rastub), patchHeap)
    {
        rastub_lockPtr = (u32)sdkCardLock;
        rastub_packetPtr = (u32)packetBuffer;
        rastub_watchPtr = (u32)watchListBuffer;
        rastub_gameCode = gameCode;
    }

    const void* GetEntryFunction() const
    {
        return GetAddressAtTarget((void*)rastub_entry);
    }
};
