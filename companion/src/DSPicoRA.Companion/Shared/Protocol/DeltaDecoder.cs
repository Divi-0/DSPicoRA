using System.Buffers.Binary;

namespace DSPicoRA.Companion.Shared.Protocol;

/// <summary>
/// Rebuilds the payload of each group from its packets: a full packet is kept as it is, a delta packet
/// (<see cref="FramePacket.IsDelta"/>) changes the words its mask names in the group's last payload. The mask has a bit
/// per word of the payload (zero-padded to a whole word), then come the changed words in order.
/// </summary>
public sealed class DeltaDecoder
{
    private byte[]?[] _payloads = [];

    /// <summary>A new list of <paramref name="groups"/> groups: nothing is known yet.</summary>
    public void Reset(int groups) => _payloads = new byte[]?[groups];

    /// <summary>A packet went missing: no group's last payload can be trusted.</summary>
    public void Forget() => Array.Clear(_payloads);

    /// <summary>
    /// The group's whole payload of <paramref name="length"/> bytes, or null when a delta can't be applied (no packet of
    /// the group since the last <see cref="Reset"/> or <see cref="Forget"/>, or a delta that doesn't fit the mask).
    /// </summary>
    public byte[]? Decode(int group, bool delta, byte[] payload, int length)
    {
        if (group < 0 || group >= _payloads.Length)
            return delta ? null : payload;
        int words = (length + 3) / 4;
        if (!delta)
        {
            var full = new byte[words * 4];
            payload.AsSpan(0, Math.Min(payload.Length, full.Length)).CopyTo(full);
            _payloads[group] = full;
            return payload;
        }
        var last = _payloads[group];
        if (last == null || last.Length != words * 4 || payload.Length < RaProtocol.DeltaMaskSize ||
            (payload.Length - RaProtocol.DeltaMaskSize) % 4 != 0)
            return null;
        int changed = 0;
        for (int i = 0; i < words; i++)
            if ((payload[i / 8] & (1 << (i % 8))) != 0)
                changed++;
        if (RaProtocol.DeltaMaskSize + 4 * changed != payload.Length)
            return null;
        int at = RaProtocol.DeltaMaskSize;
        for (int i = 0; i < words; i++)
        {
            if ((payload[i / 8] & (1 << (i % 8))) == 0)
                continue;
            payload.AsSpan(at, 4).CopyTo(last.AsSpan(4 * i));
            at += 4;
        }
        return last.AsSpan(0, length).ToArray();
    }
}

/// <summary>A tune block (<see cref="RaProtocol.TuneMagic"/>): changes one setting of the stub.</summary>
public static class TuneBlock
{
    public static byte[] Build(uint key, uint value)
    {
        var block = new byte[RaProtocol.TuneSize];
        BinaryPrimitives.WriteUInt32LittleEndian(block, RaProtocol.TuneMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(4), key);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(8), value);
        return block;
    }
}
