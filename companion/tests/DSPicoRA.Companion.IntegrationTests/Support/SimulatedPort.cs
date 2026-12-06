using DSPicoRA.Companion.Features.Connection;
using DSPicoRA.Companion.Shared.Protocol;

namespace DSPicoRA.Companion.IntegrationTests.Support;

/// <summary>
/// One open of the simulated DS's serial port. Closing it leaves the DS running, as on hardware when the port goes away
/// (the cable, or the stub dropping off the bus and coming back) and the game doesn't.
/// </summary>
public sealed class SimulatedPort : IDsLink
{
    private readonly SimulatedDs _ds;

    public string PortName => _ds.PortName;
    public event Action<FramePacket>? FrameReceived;
    public event Action<string>? Disconnected;

    public SimulatedPort(SimulatedDs ds)
    {
        _ds = ds;
        _ds.FrameReceived += OnFrame;
        _ds.Disconnected += OnDisconnected;
        _ds.PortOpened();
    }

    public void Send(byte[] block) => _ds.Send(block);

    public void Dispose()
    {
        _ds.FrameReceived -= OnFrame;
        _ds.Disconnected -= OnDisconnected;
    }

    private void OnFrame(FramePacket frame) => FrameReceived?.Invoke(frame);

    private void OnDisconnected(string reason) => Disconnected?.Invoke(reason);
}
