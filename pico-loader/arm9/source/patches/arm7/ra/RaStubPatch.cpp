#include "common.h"
#include "ra_protocol.h"
#include "RaStubPatchCode.h"
#include "RaStubPatch.h"

static_assert(RaStubPatch::BufferSize == 2 * RA_BLOCK_SIZE);

bool RaStubPatch::FindPatchTarget(PatchContext& patchContext)
{
    if (!_vblankHook.Find(patchContext))
    {
        // Not fatal: the game runs normally, it just has no achievements.
        LOG_WARNING("DSPicoRA: OSi_IrqVBlank not found, stub not installed\n");
    }
    return true;
}

void RaStubPatch::ApplyPatch(PatchContext& patchContext)
{
    if (!_vblankHook.IsFound())
        return;

    u8* packetBuffer = (u8*)_buffers;
    u8* watchListBuffer = packetBuffer + RA_BLOCK_SIZE;
    auto stubPatchCode = patchContext.GetPatchCodeCollection().AddUniquePatchCode<RaStubPatchCode>
    (
        patchContext.GetPatchHeap(),
        _sdkCardLock,
        packetBuffer,
        watchListBuffer,
        _gameCode
    );

    const void* entry = stubPatchCode->GetEntryFunction();
    _vblankHook.Redirect(entry, entry); // arm code; the thumb hook switches state through bx
    LOG_DEBUG("DSPicoRA stub at 0x%p, buffers at 0x%p, card lock at 0x%p\n", entry, _buffers, _sdkCardLock);
}
