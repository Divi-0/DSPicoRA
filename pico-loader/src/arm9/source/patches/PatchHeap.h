#pragma once
#include <array>

/// @brief Class implementing a heap intended for patch code.
///        The heap consists of a linked list of blocks of free
///        space. It is possible to add many small pieces.
class PatchHeap
{
public:
    PatchHeap();

    /// @brief Adds a block of free space to the patch heap.
    /// @param block The start of the block.
    /// @param size The size of the block.
    void AddFreeSpace(void* block, u32 size);

    /// @brief Allocated a block of the given size from the patch heap.
    /// @param size The size to allocate.
    /// @return A pointer to the allocated block if successful, or nullptr otherwise.
    void* Alloc(u32 size);

    /// @brief Allocates a block of the given size from the patch heap, if there is room.
    /// @param size The size to allocate.
    /// @return A pointer to the allocated block, or nullptr when no free block is large enough.
    void* TryAlloc(u32 size);

    /// @brief Takes the free block that ends at \p end out of the patch heap (DSPicoRA: room that the patches left
    ///        unused goes back to the game).
    /// @param end The end of the block.
    /// @return The start of the block, or nullptr when no free block ends there.
    void* TakeFreeBlockEndingAt(void* end);

private:
    struct PatchHeapBlock
    {
        PatchHeapBlock* next;
        void* block;
        u32 size;
    };

    std::array<PatchHeapBlock, 64> _blocks;
    PatchHeapBlock* _unusedBlockPool;

    PatchHeapBlock* _freeBlocks;
};
