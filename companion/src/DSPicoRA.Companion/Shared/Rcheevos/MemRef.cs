namespace DSPicoRA.Companion.Shared.Rcheevos;

/// <summary>A memory reference of the loaded game, as rcheevos holds it (see native/dspra_shim.h dspra_memref_t).
/// <paramref name="InUse"/>: something rc_client evaluates now reads it. The others (achievements already unlocked,
/// leaderboards off in this mode) are still read every frame, but nothing looks at their values.
/// A <c>{recall}</c> of a memref comes as that memref (<paramref name="Parent"/>, <paramref name="ModifierMemRef"/>),
/// read with its access type (<paramref name="ParentOperandType"/>, <paramref name="ModifierOperandType"/>).
/// <paramref name="ParentConst"/>: the parent's value when it is a constant.
/// <paramref name="ParentSize"/>, <paramref name="ModifierSize"/>: the size the parent and the modifier operand read
/// their memref with, which may be smaller than that memref's <paramref name="RcSize"/> (rcheevos shares one memref
/// between reads of an address in different sizes: a pointer read as 24 bits sits in a 32-bit memref); -1: the memref's
/// own size.</summary>
public sealed record MemRef(
    int Index,
    bool Modified,
    uint Address,
    int RcSize,
    int ValueType,
    int Parent,
    int ParentOperandType,
    int ModifierType,
    int ModifierOperandType,
    int ModifierMemRef,
    uint ModifierConst,
    bool InUse = true,
    uint ParentConst = 0,
    int ParentSize = -1,
    int ModifierSize = -1);

/// <summary>rcheevos enum values the planner needs (rc_runtime_types.h, rc_internal.h of the pinned v12.5.0).</summary>
public static class RcConst
{
    // RC_MEMSIZE_*
    public const int Size8 = 0, Size16 = 1, Size24 = 2, Size32 = 3, Size16BE = 15, Size24BE = 16, Size32BE = 17;
    public const int SizeVariable = 24;

    // RC_OPERATOR_*
    public const int OpMult = 7, OpDiv = 8, OpAnd = 9, OpXor = 10, OpMod = 11, OpAdd = 12, OpSub = 13;
    public const int OpAddAccumulator = 15, OpIndirectRead = 17;

    // RC_OPERAND_*
    public const int OperandAddress = 0, OperandDelta = 1, OperandConst = 2, OperandPrior = 5;

    public const int ValueTypeNone = 0;

    /// <summary>Bytes rcheevos asks the read callback for, for a memref of this size (rc_memref_shared_size:
    /// bits and nibbles read one byte, 24-bit reads four, BE/float variants read their LE width).</summary>
    public static int ReadBytes(int rcSize) => rcSize switch
    {
        Size8 => 1,
        Size16 => 2,
        Size24 or Size32 => 4,
        >= 4 and <= 14 => 1,   // LOW, HIGH, BIT_0..7, BITCOUNT
        Size16BE => 2,
        >= 16 and <= 24 => 4,  // 24/32 BE, floats, MBF32, DOUBLE32, VARIABLE
        _ => 4,
    };
}
