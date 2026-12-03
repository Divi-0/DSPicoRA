using System.Buffers.Binary;
using System.Text;

namespace DSPicoRA.Companion.Shared.Protocol;

/// <summary>
/// The companion's answer to the Connect App (dspicora.nds, <see cref="RaProtocol.InfoFeatureConnectApp"/>): tells the DS
/// that the companion is there, and who is logged in. The DS echoes the version in its frame packets' list version.
/// Layout: protocol/ra_protocol.h RA_HELLO_*.
/// </summary>
public static class HelloBlock
{
    public static byte[] Build(ushort version, string? username)
    {
        var b = new byte[RaProtocol.HelloSize];
        BinaryPrimitives.WriteUInt32LittleEndian(b, RaProtocol.HelloMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4), version);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(6), username != null ? RaProtocol.HelloFlagLoggedIn : (ushort)0);
        if (username != null)
        {
            // printable ASCII only: the DS console shows nothing else, and the field ends NUL padded
            var ascii = new string(username.Where(c => c >= 0x20 && c < 0x7F).Take(RaProtocol.HelloUserLength - 1).ToArray());
            Encoding.ASCII.GetBytes(ascii, b.AsSpan(RaProtocol.HelloUserOffset));
        }
        return b;
    }
}
