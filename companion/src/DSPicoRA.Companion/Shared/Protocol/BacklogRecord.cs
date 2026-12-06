using System.Buffers.Binary;

namespace DSPicoRA.Companion.Shared.Protocol;

/// <summary>
/// One record of a RAF4 backlog packet (<see cref="RaProtocol.Frame4Magic"/>): group 0 as it was in a VBlank in which
/// the stub couldn't send (the game's ARM9 had the card slot, say). Its data is group 0's whole payload, zero-padded to a
/// whole word, or a delta against the record before it, laid out like a RAF3 delta packet's payload.
/// </summary>
public sealed class BacklogRecord
{
    /// <summary>The VBlank the record was read in (the stub's counter, as in every packet's header).</summary>
    public uint VBlank { get; init; }
    /// <summary>The data is group 0's whole payload; otherwise a delta against the record before.</summary>
    public bool IsFull { get; init; }
    public required byte[] Data { get; init; }

    /// <summary>
    /// The records of a RAF4 packet's payload, in order, or null when they don't add up: a record running past the
    /// payload, data that isn't whole words, or another count than the header's (<paramref name="count"/>).
    /// </summary>
    public static IReadOnlyList<BacklogRecord>? Parse(ReadOnlySpan<byte> payload, int count)
    {
        var records = new List<BacklogRecord>(count);
        int at = 0;
        while (at < payload.Length)
        {
            if (payload.Length - at < RaProtocol.BacklogRecordHeaderSize)
                return null;
            var header = payload[at..];
            int length = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
            if (length % 4 != 0 || length > payload.Length - at - RaProtocol.BacklogRecordHeaderSize)
                return null;
            records.Add(new BacklogRecord
            {
                VBlank = BinaryPrimitives.ReadUInt32LittleEndian(header),
                IsFull = (header[6] & RaProtocol.BacklogRecordFull) != 0,
                Data = header.Slice(RaProtocol.BacklogRecordHeaderSize, length).ToArray(),
            });
            at += RaProtocol.BacklogRecordHeaderSize + length;
        }
        return records.Count == count ? records : null;
    }
}
