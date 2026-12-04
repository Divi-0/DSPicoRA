#pragma once
#include "patches/PatchContext.h"

/// @brief Finds the end of the arm7 OSi_IrqVBlank handler and redirects it to a function of our own.
///        The function is entered with the handler's saved {r3, lr} (or {pad, lr}) still on the stack,
///        and must pop those two words itself before returning to the saved lr.
///        Shared by the cheat engine and the DSPicoRA stub.
class Arm7VBlankHook
{
public:
    /// @brief Searches the arm7 binary for one of the known OSi_IrqVBlank signatures.
    /// @return True when a signature was found.
    bool Find(PatchContext& patchContext);

    /// @brief Writes the jump to the given functions.
    /// @param armFunction Function to use when the handler is arm code.
    /// @param thumbFunction Function to use when the handler is thumb code (address with bit 0 set
    ///        for a thumb target, or an arm address).
    void Redirect(const void* armFunction, const void* thumbFunction) const;

    bool IsFound() const { return _vblankIrqHandler != nullptr; }

    /// @brief The patched location (diagnostics).
    const void* GetPatchLocation() const { return (const u8*)_vblankIrqHandler + _patchOffset; }
    bool IsThumb() const { return _thumb; }

    /// @brief Whether the found handler is thumb code, decided from its first instruction.
    bool IsThumbHandler() const;

private:
    u32* _vblankIrqHandler = nullptr;
    int _patchOffset = 0;
    bool _thumb = false;
};
