#pragma once
#include "patches/Patch.h"
#include "../Arm7VBlankHook.h"

/// @brief DSPicoRA for stock DSpico firmware: installs the rausb stub (pico-loader/rausb) in the arm7
///        vblank handler. The stub drives the cart's USB controller itself through the stock firmware
///        commands E8-EB, so no firmware change is needed. Too big for the arm7 patch space, so it
///        lives in reserved main memory (like the cheat data) and is relocated there.
///        Uses the same hook as the cheat engine, so the two are mutually exclusive.
/// @brief RetroAchievements game hash from the arm7 loader (PICO_RA_STOCK builds): [0] = 1 when valid,
///        [1..4] = the 16 MD5 bytes. Filled in by main.cpp before the arm7 patches are applied.
extern u32 gRaUsbRomHash[5];

class RaUsbStubPatch : public Patch
{
public:
    /// @param target GetReservedSize() bytes of reserved main memory, 32 byte aligned, as the arm7 sees it.
    /// @param sdkCardLock The SDK card lock word the game uses.
    /// @param handoff TakeHandoff()'s result: the Connect App's USB device to take over.
    /// @param cheatsOff True when the launcher asked for cheats and they were left out for RA.
    RaUsbStubPatch(void* target, const void* sdkCardLock, u32 gameCode, u32 handoff, const u32 lineCoding[2],
        bool cheatsOff)
        : _target(target), _sdkCardLock(sdkCardLock), _gameCode(gameCode), _handoff(handoff),
          _lineCoding { lineCoding[0], lineCoding[1] }, _cheatsOff(cheatsOff) { }

    bool FindPatchTarget(PatchContext& patchContext) override;
    void ApplyPatch(PatchContext& patchContext) override;

    /// @brief Bytes of main memory the stub needs (image and bss), rounded up to 32.
    static u32 GetReservedSize();

    /// @brief Reads the Connect App's hand-over record (dspicora.nds, protocol/ra_protocol.h RA_HANDOFF_*) from
    ///        the firmware's endpoint buffer and consumes it. Card bus access from the arm9: call only while the
    ///        arm7 loader waits for the arm7 patches.
    /// @return 0 without a hand-over record (a plain start), else 0x80000000 | RA_HANDOFF_FLAG_*; lineCoding gets the CDC line coding.
    static u32 TakeHandoff(u32 lineCoding[2]);

private:
    void* _target;
    const void* _sdkCardLock;
    u32 _gameCode;
    u32 _handoff;
    u32 _lineCoding[2];
    bool _cheatsOff;
    Arm7VBlankHook _vblankHook;
};
