#pragma once
#include "patches/Patch.h"
#include "../Arm7VBlankHook.h"

/// @brief Arm7 patch that adds the DSPicoRA stub to the vblank interrupt handler.
///        The stub streams watched main memory to the DSpico firmware, which forwards it over USB.
///        Uses the same hook as the cheat engine, so the two are mutually exclusive.
class RaStubPatch : public Patch
{
public:
    /// @param buffers RA_BLOCK_SIZE * 2 bytes of reserved main memory (frame packet, watch list).
    /// @param sdkCardLock The SDK card lock word the game uses.
    RaStubPatch(void* buffers, const void* sdkCardLock, u32 gameCode)
        : _buffers(buffers), _sdkCardLock(sdkCardLock), _gameCode(gameCode) { }

    bool FindPatchTarget(PatchContext& patchContext) override;
    void ApplyPatch(PatchContext& patchContext) override;

    /// @brief Bytes of main memory the stub needs.
    static constexpr u32 BufferSize = 2 * 512;

private:
    void* _buffers;
    const void* _sdkCardLock;
    u32 _gameCode;
    Arm7VBlankHook _vblankHook;
};
