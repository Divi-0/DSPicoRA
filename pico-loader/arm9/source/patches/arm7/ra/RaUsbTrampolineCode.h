#pragma once
#include "sections.h"
#include "patches/PatchCode.h"

DEFINE_SECTION_SYMBOLS(patch_rausbtramp);

extern "C" void rausbtramp_entry(void);

extern u32 rausbtramp_checkPtr1;
extern u32 rausbtramp_check1;
extern u32 rausbtramp_checkPtr2;
extern u32 rausbtramp_check2;
extern u32 rausbtramp_target;
extern u32 rausbtramp_skips;

/// @brief Arm7 wram trampoline to the rausb stub in main memory, see RaUsbTrampolineCode.s.
class RaUsbTrampolineCode : public PatchCode
{
public:
    RaUsbTrampolineCode(PatchHeap& patchHeap, const void* checkPtr1, u32 check1,
        const void* checkPtr2, u32 check2, const void* target)
        : PatchCode(SECTION_START(patch_rausbtramp), SECTION_SIZE(patch_rausbtramp), patchHeap)
    {
        rausbtramp_checkPtr1 = (u32)checkPtr1;
        rausbtramp_check1 = check1;
        rausbtramp_checkPtr2 = (u32)checkPtr2;
        rausbtramp_check2 = check2;
        rausbtramp_target = (u32)target;
        rausbtramp_skips = 0;
    }

    const void* GetEntryFunction() const
    {
        return GetAddressAtTarget((void*)rausbtramp_entry);
    }

    const void* GetSkipCounter() const
    {
        return GetAddressAtTarget(&rausbtramp_skips);
    }
};
