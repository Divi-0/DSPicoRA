using DSPicoRA.Companion.Shared.Protocol;

namespace DSPicoRA.Companion.Features.Connection;

/// <summary>A connection to the stub: the serial port (<see cref="DsLink"/>) or a simulated DS for tests.</summary>
public interface IDsLink : IDisposable
{
    string PortName { get; }
    event Action<FramePacket>? FrameReceived;
    event Action<string>? Disconnected;
    void Send(byte[] block);
}
