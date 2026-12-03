namespace DSPicoRA.Companion.Shared.Rcheevos;

/// <summary>A memory reference of the loaded game, as rcheevos holds it (see native/dspra_shim.h dspra_memref_t).</summary>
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
    uint ModifierConst);

/// <summary>rcheevos enum values the planner needs (rc_runtime_types.h, rc_internal.h of the pinned v12.5.0).</summary>
public static class RcConst
{
    // RC_MEMSIZE_*
    public const int Size8 = 0, Size16 = 1, Size24 = 2, Size32 = 3, Size16BE = 15, Size24BE = 16, Size32BE = 17;
    public const int SizeVariable = 24;

    // RC_OPERATOR_*
    public const int OpMult = 7, OpDiv = 8, OpAnd = 9, OpXor = 10, OpMod = 11, OpAdd = 12, OpSub = 13;
    public const int OpIndirectRead = 17;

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
