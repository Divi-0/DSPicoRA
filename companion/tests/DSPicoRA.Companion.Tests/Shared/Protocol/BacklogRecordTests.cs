using System.Buffers.Binary;
using DSPicoRA.Companion.Shared.Protocol;

namespace DSPicoRA.Companion.Tests.Shared.Protocol;

public class BacklogRecordTests
{
    [Fact]
    public void GivenAFullRecordAndADelta_WhenParsingThePayload_ThenBothComeOutInOrder()
    {
        // Arrange
        var delta = new byte[RaProtocol.DeltaMaskSize + 4];
        delta[0] = 0x02;
        var payload = CreateRecord(100, full: true, [1, 2, 3, 4, 5, 6, 7, 8]).Concat(CreateRecord(101, full: false, delta))
            .ToArray();

        // Act
        var records = BacklogRecord.Parse(payload, 2).ShouldNotBeNull();

        // Assert
        records.Select(r => (r.VBlank, r.IsFull, r.Data.Length)).ShouldBe([(100u, true, 8), (101u, false, 20)]);
        records[0].Data.ShouldBe([1, 2, 3, 4, 5, 6, 7, 8]);
    }

    [Fact]
    public void GivenAnEmptyPayload_WhenTheHeaderSaysNoRecords_ThenThereAreNone()
    {
        // Arrange: nothing (an empty packet)

        // Act
        var records = BacklogRecord.Parse([], 0);

        // Assert
        records.ShouldNotBeNull().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("another count than the header's", 2, 8, 0)]
    [InlineData("data running past the payload", 1, 12, 0)]
    [InlineData("data that isn't whole words", 1, 6, 0)]
    [InlineData("half a header behind the record", 1, 8, 4)]
    public void GivenAPayloadThatDoesntAddUp_WhenParsingIt_ThenThereAreNoRecords(string what, int count, int dataLength,
        int trailing)
    {
        // Arrange
        var record = CreateRecord(7, full: true, new byte[8]);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), (ushort)dataLength);
        var payload = record.Concat(new byte[trailing]).ToArray();

        // Act
        var records = BacklogRecord.Parse(payload, count);

        // Assert
        records.ShouldBeNull(what);
    }

    /// <summary>One record as the stub writes it: u32 VBlank, u16 data bytes, u8 flags, u8 0, then the data.</summary>
    private static byte[] CreateRecord(uint vblank, bool full, byte[] data)
    {
        var record = new byte[RaProtocol.BacklogRecordHeaderSize + data.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(record, vblank);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), (ushort)data.Length);
        record[6] = (byte)(full ? RaProtocol.BacklogRecordFull : 0);
        data.CopyTo(record, RaProtocol.BacklogRecordHeaderSize);
        return record;
    }
}
