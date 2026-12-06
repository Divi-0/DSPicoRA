#include "common.h"
#include <libtwl/mem/memNtrWram.h>
#include "ModuleParamsLocator.h"
#include "SdkVersion.h"
#include "sharedMemory.h"
#include "gameCode.h"
#include "cache.h"
#include "errorDisplay/ErrorDisplay.h"
#include "patches/PatchCollection.h"
#include "patches/PatchContext.h"
#include "patches/platform/LoaderPlatform.h"
#include "patches/arm7/sdk2to4/CardiTaskThreadPatch.h"
#include "patches/arm7/sdk5/BannerSavePatch.h"
#include "patches/arm7/sdk5/CardiDoTaskFromArm9Patch.h"
#include "patches/arm7/OsGetInitArenaLoPatch.h"
#include "patches/arm7/DisableArm7WramClearPatch.h"
#include "patches/arm7/sdk5/Sdk5DsiSdCardRedirectPatch.h"
#include "patches/arm7/PokemonDownloaderArm7Patch.h"
#include "patches/arm7/cheats/CheatEnginePatch.h"
#include "patches/arm7/ra/RaStubPatch.h"
#include "patches/arm7/ra/RaUsbStubPatch.h"
#include "Arm7Patcher.h"

static u32 correctAddress(u32 address, const nds_header_ntr_t* romHeader)
{
    if (gIsDsiMode && romHeader->unitCode == 0)
    {
        return address & ~0xC00000; // 0x023...
    }
    else
    {
        return address | 0x800000; // make sure it ends up in the right place while in 16MB mode
    }
}

void* Arm7Patcher::ApplyPatches(const LoaderPlatform* loaderPlatform, u32 cheatsLength,
    void*& cheatsPtr, char*& bannerSavePathPtr, bool runInDSiMode) const
{
    cheatsPtr = nullptr;
    auto romHeader = (const nds_header_ntr_t*)TWL_SHARED_MEMORY->ntrSharedMem.romHeader;
    auto twlRomHeader = (const nds_header_twl_t*)TWL_SHARED_MEMORY->twlRomHeader;
    ModuleParamsLocator moduleParamsLocator;
    auto moduleParams = moduleParamsLocator.FindModuleParams(romHeader);
    SdkVersion sdkVersion = moduleParams ? moduleParams->sdkVersion : 0u;
    if (!moduleParams && romHeader->gameCode == GAMECODE("AS2E"))
    {
        // Spider-Man 2 (USA) is probably the only game without module params
        sdkVersion = 0x02004F50;
    }
    std::unique_ptr<IAutoloadAdjuster> arm7Autoload; // TODO unused
    std::unique_ptr<IAutoloadAdjuster> arm7iAutoload;
    if (runInDSiMode)
    {
        auto arm7iModuleParams = (const module_params_twl_t*)(twlRomHeader->arm7LoadAddress + twlRomHeader->arm7iModuleParamsAddress);
        arm7iAutoload = std::make_unique<AutoloadAdjuster<autoload_list_entry_sdk5_t>>(
            (autoload_list_entry_sdk5_t*)arm7iModuleParams->autoloadListStart,
            (autoload_list_entry_sdk5_t*)arm7iModuleParams->autoloadListEnd,
            arm7iModuleParams->autoloadStart);
    }
    PatchCollection patchCollection;
    LOG_DEBUG("Arm7 region: 0x%x - 0x%x\n", romHeader->arm7LoadAddress, romHeader->arm7LoadAddress + romHeader->arm7Size);
    PatchContext patchContext
    {
        (void*)romHeader->arm7LoadAddress,
        romHeader->arm7Size,
        std::move(arm7Autoload),
        (romHeader->SupportsDsiMode()) ? (void*)twlRomHeader->arm7iLoadAddress : nullptr,
        (romHeader->SupportsDsiMode()) ? twlRomHeader->arm7iSize : 0,
        std::move(arm7iAutoload),
        sdkVersion,
        romHeader->gameCode,
        romHeader->softwareVersion,
        loaderPlatform
    };
    void* patchSpaceStart = nullptr;
    if (sdkVersion != 0)
    {
        mem_setNtrWramMapping(MEM_NTR_WRAM_ARM9, MEM_NTR_WRAM_ARM9);
        auto arm7ArenaPatch = new OsGetInitArenaLoPatch();
        patchCollection.AddPatch(arm7ArenaPatch);

        if (!arm7ArenaPatch->FindPatchTarget(patchContext))
        {
            ErrorDisplay().PrintError("Failed to apply arm7 patches.");
        }

        const u32 arm7PatchSpaceSize = 0x800;
        void* privateWramHeapStart = arm7ArenaPatch->GetArm7PrivateWramArenaLo();
        u32 mainMemoryArenaLo = (u32)arm7ArenaPatch->GetMainMemoryArenaLo();
        if (0x0380F780 - (u32)privateWramHeapStart - 0x2100 >= arm7PatchSpaceSize)
        {
            patchSpaceStart = privateWramHeapStart;
            arm7ArenaPatch->SetArm7PrivateWramArenaLo((u8*)patchSpaceStart + arm7PatchSpaceSize);
        }
        else
        {
            LOG_DEBUG("Arm 7 patches placed in main memory\n");
            patchSpaceStart = (void*)correctAddress(mainMemoryArenaLo, romHeader);
            mainMemoryArenaLo += arm7PatchSpaceSize;
        }

        patchContext.GetPatchHeap().AddFreeSpace(patchSpaceStart, arm7PatchSpaceSize);
        u8* raRoomStart = nullptr; // DSPicoRA: start of the room for the stub's hot path, if there is one

#if defined(PICO_RA_STOCK) && defined(PICO_LOADER_TARGET_DSPICO)
        // DSPicoRA: achievements only for a game started after the Connect App (dspicora.nds) handed its USB
        // device over (a connected start); otherwise (a plain start) this loader behaves like the stock one.
        // RetroAchievements requires cheats off, and the stub shares the cheat engine's vblank hook, so a connected
        // start leaves the cheats out.
        u32 raLineCoding[2] = { 0, 0 };
        u32 raHandoff = RaUsbStubPatch::TakeHandoff(raLineCoding);
        bool raCheatsOff = false;
        RaUsbStubPatch* raUsbStubPatch = nullptr;
        if (raHandoff != 0 && cheatsLength > 0)
        {
            LOG_WARNING("DSPicoRA: connected start, cheats left out\n");
            cheatsLength = 0;
            raCheatsOff = true;
        }
        // The stub's hot path runs every frame and is much faster from wram. Room for it on top of the patch space,
        // under the same rule (0x2100 bytes of the arena stay the game's); it joins the patch space's free block.
        // The arm7 loader copies the patch space into the game's wram: gRaArm7PatchSpaceExtra makes it copy the room
        // too (without that, the part of the hot path past the first 2 KB ran as junk and froze the game).
        gRaArm7PatchSpaceExtra = 0;
        u32 raHotRoom = raHandoff != 0 ? RaUsbStubPatch::GetHotRoom() : 0;
        u8* wramArenaLo = (u8*)arm7ArenaPatch->GetArm7PrivateWramArenaLo();
        if (raHotRoom != 0 && patchSpaceStart == privateWramHeapStart &&
            (u32)wramArenaLo + 0x2100 + raHotRoom <= 0x0380F780)
        {
            patchContext.GetPatchHeap().AddFreeSpace(wramArenaLo, raHotRoom);
            arm7ArenaPatch->SetArm7PrivateWramArenaLo(wramArenaLo + raHotRoom);
            gRaArm7PatchSpaceExtra = raHotRoom;
            raRoomStart = wramArenaLo;
        }
#endif

        if (cheatsLength > 0)
        {
            void* cheats = (void*)correctAddress(mainMemoryArenaLo, romHeader);
            LOG_DEBUG("Cheats placed at 0x%p\n", cheats);
            cheatsPtr = cheats;
            patchCollection.AddPatch(new CheatEnginePatch(cheats));
            mainMemoryArenaLo += cheatsLength;
        }

#if defined(PICO_RA_STOCK) && defined(PICO_LOADER_TARGET_DSPICO)
        if (raHandoff == 0)
        {
            LOG_DEBUG("DSPicoRA: plain start (no Connect App hand-over), achievements stub not installed\n");
        }
        else if (cheatsLength == 0 && RaUsbStubPatch::GetReservedSize() != 0)
        {
            // DSPicoRA, stock firmware: the stub drives USB itself and lives in reserved main memory.
            mainMemoryArenaLo = (mainMemoryArenaLo + 31) & ~31;
            void* stub = (void*)correctAddress(mainMemoryArenaLo, romHeader);
            mainMemoryArenaLo += RaUsbStubPatch::GetReservedSize();
            // SDK card lock word (HW_CARD_LOCK_BUF): TWL-aware games use the 0x02FFF... shared area.
            const void* sdkCardLock = (const void*)(romHeader->unitCode == 0 ? 0x027FFFE0 : 0x02FFFFE0);
            raUsbStubPatch = new RaUsbStubPatch(stub, sdkCardLock, romHeader->gameCode, raHandoff,
                raLineCoding, raCheatsOff);
        }
        else
        {
            LOG_WARNING("DSPicoRA: stub blob invalid, achievements stub not installed\n");
        }
#elif defined(PICO_RA) && defined(PICO_LOADER_TARGET_DSPICO)
        if (cheatsLength == 0)
        {
            // DSPicoRA: packet and watch list buffers for the stub, reserved like the cheat data.
            mainMemoryArenaLo = (mainMemoryArenaLo + 31) & ~31;
            void* raBuffers = (void*)correctAddress(mainMemoryArenaLo, romHeader);
            mainMemoryArenaLo += RaStubPatch::BufferSize;
            // SDK card lock word (HW_CARD_LOCK_BUF): TWL-aware games use the 0x02FFF... shared area.
            const void* sdkCardLock = (const void*)(romHeader->unitCode == 0 ? 0x027FFFE0 : 0x02FFFFE0);
            patchCollection.AddPatch(new RaStubPatch(raBuffers, sdkCardLock, romHeader->gameCode));
        }
        else
        {
            LOG_WARNING("DSPicoRA: cheats are enabled, achievements stub not installed\n");
        }
#endif

        if (romHeader->unitCode == 0) // seems only present on NITRO, not on HYBRID or LIMITED
        {
            patchCollection.AddPatch(new DisableArm7WramClearPatch());
        }

        if (sdkVersion.IsTwlSdk())
        {
            if (runInDSiMode && (twlRomHeader->HasNandAccess() || twlRomHeader->HasSdAccess()))
            {
                patchCollection.AddPatch(new Sdk5DsiSdCardRedirectPatch());
            }

            if (twlRomHeader->IsDsiWare())
            {
                if (twlRomHeader->twlFlags2 & NDS_HEADER_TWL_FLAGS_2_HAS_BANNER_SAVE)
                {
                    char* bannerSavePath = (char*)correctAddress(mainMemoryArenaLo, romHeader);
                    LOG_DEBUG("Banner save path placed at 0x%p\n", bannerSavePath);
                    bannerSavePathPtr = bannerSavePath;
                    patchCollection.AddPatch(new BannerSavePatch(bannerSavePath));
                    mainMemoryArenaLo += 64;
                }
            }
            else
            {
                void* saveTmpBuffer = (void*)correctAddress(mainMemoryArenaLo, romHeader);
                mainMemoryArenaLo += 512;
                patchCollection.AddPatch(new CardiDoTaskFromArm9Patch(saveTmpBuffer));
            }
        }
        else
        {
            void* saveTmpBuffer = (void*)correctAddress(mainMemoryArenaLo, romHeader);
            mainMemoryArenaLo += 512;
            patchCollection.AddPatch(new CardiTaskThreadPatch(saveTmpBuffer));
        }

        if (*(vu32*)0x02FFF00C == GAMECODE("ADAJ") &&
            romHeader->arm9LoadAddress == 0x02004000 &&
            romHeader->arm9EntryAddress == 0x02004800)
        {
            // pokemon downloader
            patchCollection.AddPatch(new PokemonDownloaderArm7Patch());
        }

#if defined(PICO_RA_STOCK) && defined(PICO_LOADER_TARGET_DSPICO)
        // Added last, so it is applied last: the stub's hot path takes what the other arm7 patches leave of the
        // patch space, and goes to main memory when that isn't enough.
        if (raUsbStubPatch)
        {
            patchCollection.AddPatch(raUsbStubPatch);
        }
#endif

        arm7ArenaPatch->SetMainMemoryArenaLo((void*)mainMemoryArenaLo);

        // The arm7 patcher uses the fact that the ntr wram is mirrored over the entire 03 region.
        // Since the reserved patch space is smaller than the ntr wram, it will never overlap.
        // As a result, the patcher can use arm7 addresses for placing patches.
        // The arm7 will copy the patch data to the actual arm7 location afterwards.

        // If in DSi mode and the rom is a DSi rom, temporarily disable twl wram to let ntr wram cover the entire 03 region.
        u32 mbk6 = 0;
        u32 mbk7 = 0;
        u32 mbk8 = 0;
        if (runInDSiMode)
        {
            mbk6 = REG_MBK6;
            mbk7 = REG_MBK7;
            mbk8 = REG_MBK8;
            REG_MBK6 = 0;
            REG_MBK7 = 0;
            REG_MBK8 = 0;
        }

        if (!patchCollection.TryPerformPatches(patchContext))
        {
            ErrorDisplay().PrintError("Failed to apply arm7 patches.");
        }

#if defined(PICO_RA_STOCK) && defined(PICO_LOADER_TARGET_DSPICO)
        // DSPicoRA: the room was sized for the whole hot path, but the hot path starts in what the other patches
        // left of the patch space, so the end of the room stays free (or all of it, if the hot path went to main
        // memory). The stub is the last patch, and the heap allocates from the low end: that free end goes back to
        // the game's arena, which its arm7 SDK heap needs (Pokemon SoulSilver froze with 0x2100 bytes left).
        if (raRoomStart != nullptr)
        {
            u8* roomEnd = raRoomStart + gRaArm7PatchSpaceExtra;
            u8* freeStart = (u8*)patchContext.GetPatchHeap().TakeFreeBlockEndingAt(roomEnd);
            if (freeStart != nullptr)
            {
                u8* arenaLo = (u8*)(((u32)freeStart + 31) & ~31);
                if (arenaLo < raRoomStart)
                    arenaLo = raRoomStart;
                if (arenaLo < roomEnd)
                {
                    LOG_DEBUG("DSPicoRA: 0x%X bytes of the hot path room back to the game\n", roomEnd - arenaLo);
                    arm7ArenaPatch->SetArm7PrivateWramArenaLo(arenaLo);
                    arm7ArenaPatch->ApplyPatch(patchContext);
                    gRaArm7PatchSpaceExtra = arenaLo - raRoomStart;
                }
            }
        }
#endif
        dc_flushAll();
        dc_drainWriteBuffer();
        ic_invalidateAll();

        // If in DSi mode and the rom is a DSi rom, restore twl wram.
        if (runInDSiMode)
        {
            REG_MBK6 = mbk6;
            REG_MBK7 = mbk7;
            REG_MBK8 = mbk8;
        }

        mem_setNtrWramMapping(MEM_NTR_WRAM_ARM7, MEM_NTR_WRAM_ARM7);
    }
    else
    {
        LOG_DEBUG("Module params not found!\n");
    }
    return (u32)patchSpaceStart < 0x03000000 ? nullptr : patchSpaceStart;
}
