#include "common.h"
#include "CheatEnginePatchCode.h"
#include "CheatEnginePatch.h"

bool CheatEnginePatch::FindPatchTarget(PatchContext& patchContext)
{
    return _vblankHook.Find(patchContext);
}

void CheatEnginePatch::ApplyPatch(PatchContext& patchContext)
{
    if (!_vblankHook.IsFound() || !_cheats)
        return;

    auto cheatEnginePatchCode = patchContext.GetPatchCodeCollection().AddUniquePatchCode<CheatEnginePatchCode>
    (
        patchContext.GetPatchHeap(),
        _cheats
    );

    _vblankHook.Redirect(cheatEnginePatchCode->GetCheatEngineFunctionArm(),
        cheatEnginePatchCode->GetCheatEngineFunction());
    LOG_DEBUG("Cheats enabled\n");
}
