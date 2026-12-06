using System.Buffers.Binary;
using DSPicoRA.Companion.Shared.Protocol;

namespace DSPicoRA.Companion.Tests.Shared.Protocol;

public class DeltaDecoderTests
{
    [Fact]
    public void GivenAFullPacket_WhenDecodingIt_ThenThePayloadComesBackAsItIs()
    {
        // Arrange
        var decoder = new DeltaDecoder();
        decoder.Reset(2);
        var full = Bytes(200, seed: 1);

        // Act
        var payload = decoder.Decode(1, delta: false, full, 200);

        // Assert
        payload.ShouldBe(full);
    }

    [Fact]
    public void GivenAFullPacketBefore_WhenADeltaArrives_ThenOnlyTheWordsItsMaskNamesChange()
    {
        // Arrange
        var decoder = new DeltaDecoder();
        decoder.Reset(1);
        var full = Bytes(200, seed: 1);
        decoder.Decode(0, delta: false, full, 200);
        var delta = Delta(new Dictionary<int, uint> { [1] = 0x11223344, [16] = 0xAABBCCDD });

        // Act
        var payload = decoder.Decode(0, delta: true, delta, 200).ShouldNotBeNull();

        // Assert
        var expected = (byte[])full.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(4), 0x11223344);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(64), 0xAABBCCDD);
        payload.ShouldBe(expected);
    }

    [Fact]
    public void GivenTwoDeltasInARow_WhenTheSecondArrives_ThenItBuildsOnTheFirst()
    {
        // Arrange
        var decoder = new DeltaDecoder();
        decoder.Reset(1);
        decoder.Decode(0, delta: false, new byte[200], 200);
        decoder.Decode(0, delta: true, Delta(new Dictionary<int, uint> { [0] = 7 }), 200);

        // Act
        var payload = decoder.Decode(0, delta: true, Delta(new Dictionary<int, uint> { [2] = 9 }), 200).ShouldNotBeNull();

        // Assert
        BinaryPrimitives.ReadUInt32LittleEndian(payload).ShouldBe(7u);
        BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(8)).ShouldBe(9u);
    }

    [Fact]
    public void GivenNoPacketOfTheGroupYet_WhenADeltaArrives_ThenItCantBeDecoded()
    {
        // Arrange
        var decoder = new DeltaDecoder();
        decoder.Reset(2);
        decoder.Decode(0, delta: false, Bytes(200, seed: 1), 200);

        // Act
        var payload = decoder.Decode(1, delta: true, Delta([]), 200);

        // Assert
        payload.ShouldBeNull();
    }

    [Fact]
    public void GivenAPacketWentMissing_WhenADeltaArrives_ThenItCantBeDecoded()
    {
        // Arrange
        var decoder = new DeltaDecoder();
        decoder.Reset(1);
        decoder.Decode(0, delta: false, Bytes(200, seed: 1), 200);
        decoder.Forget();

        // Act
        var payload = decoder.Decode(0, delta: true, Delta([]), 200);

        // Assert
        payload.ShouldBeNull();
    }

    [Fact]
    public void GivenADeltaWhoseMaskNamesMoreWordsThanItCarries_WhenDecodingIt_ThenItIsRejected()
    {
        // Arrange
        var decoder = new DeltaDecoder();
        decoder.Reset(1);
        decoder.Decode(0, delta: false, Bytes(200, seed: 1), 200);
        var delta = Delta(new Dictionary<int, uint> { [3] = 1 });
        delta[0] |= 0x01; // word 0 named too, but not carried

        // Act
        var payload = decoder.Decode(0, delta: true, delta, 200);

        // Assert
        payload.ShouldBeNull();
    }

    [Fact]
    public void GivenAnOddPayloadLength_WhenItsLastWordChanges_ThenOnlyTheBytesInsideThePayloadComeBack()
    {
        // Arrange
        var decoder = new DeltaDecoder();
        decoder.Reset(1);
        decoder.Decode(0, delta: false, Bytes(101, seed: 3), 101);

        // Act
        var payload = decoder.Decode(0, delta: true, Delta(new Dictionary<int, uint> { [25] = 0x12 }), 101).ShouldNotBeNull();

        // Assert
        payload.Length.ShouldBe(101);
        payload[100].ShouldBe((byte)0x12);
    }

    [Fact]
    public void GivenAGroupByteWithTheDeltaBit_WhenParsingThePacket_ThenGroupAndDeltaAreApart()
    {
        // Arrange
        var data = new byte[RaProtocol.FrameHeaderSize + RaProtocol.DeltaMaskSize];
        BinaryPrimitives.WriteUInt32LittleEndian(data, RaProtocol.Frame3Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x0E), RaProtocol.DeltaMaskSize);
        data[0x10] = 5 | RaProtocol.Frame3GroupDelta;
        data[0x11] = 9;

        // Act
        var packet = FramePacket.Parse(data).ShouldNotBeNull();

        // Assert
        packet.Group.ShouldBe(5);
        packet.IsDelta.ShouldBeTrue();
        packet.Groups.ShouldBe(9);
    }

    [Fact]
    public void GivenTheDeltaFlag_WhenBuildingALongList_ThenEveryBlockCarriesIt()
    {
        // Arrange
        var entries = Enumerable.Range(0, 100).Select(i => WatchEntry.Absolute(0x02100000 + (uint)(4 * i), 4)).ToList();

        // Act
        var blocks = WatchBlock.BuildLong(3, entries, RaProtocol.Watch2FlagDelta);

        // Assert
        blocks.Count.ShouldBe(2);
        blocks.Select(b => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(RaProtocol.Watch2FlagsOffset)))
              .ShouldAllBe(flags => flags == RaProtocol.Watch2FlagDelta);
    }

    /// <summary>A payload of <paramref name="length"/> bytes that differ from each other.</summary>
    private static byte[] Bytes(int length, int seed)
    {
        var bytes = new byte[length];
        for (int i = 0; i < length; i++)
            bytes[i] = (byte)(seed * 31 + i * 7);
        return bytes;
    }

    /// <summary>A delta payload: the mask for the given words, then their new values in word order.</summary>
    private static byte[] Delta(Dictionary<int, uint> words)
    {
        var delta = new byte[RaProtocol.DeltaMaskSize + 4 * words.Count];
        int at = RaProtocol.DeltaMaskSize;
        foreach (var (index, value) in words.OrderBy(w => w.Key))
        {
            delta[index / 8] |= (byte)(1 << (index % 8));
            BinaryPrimitives.WriteUInt32LittleEndian(delta.AsSpan(at), value);
            at += 4;
        }
        return delta;
    }
}
