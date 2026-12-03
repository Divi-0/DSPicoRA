using System.IO.Ports;
using DSPicoRA.Companion.Shared.Protocol;

namespace DSPicoRA.Companion.Features.Connection;

/// <summary>
/// The CDC serial port to the stub: a reader thread that cuts the stream into frame packets, and watch-block writes.
/// Events are raised on the reader thread.
/// </summary>
public sealed class DsLink : IDsLink
{
    private readonly SerialPort _port;
    private readonly Thread _reader;
    private readonly FrameReader _frames = new();
    private volatile bool _closing;

    public string PortName { get; }
    public event Action<FramePacket>? FrameReceived;
    /// <summary>The port went away (DS switched off or rebooted, cable pulled). Raised once.</summary>
    public event Action<string>? Disconnected;
    public long Resyncs => _frames.Resyncs;

    public DsLink(string portName)
    {
        PortName = portName;
        _port = new SerialPort(portName, 115200)
        {
            DtrEnable = true, // the RA firmware path waits for DTR; the stock stub doesn't care
            RtsEnable = true,
            ReadTimeout = 500,
            WriteTimeout = 2000,
            ReadBufferSize = 64 * 1024,
        };
        _port.Open();
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "DsLink reader " + portName };
        _reader.Start();
    }

    public void Send(byte[] block)
    {
        lock (_port)
            _port.BaseStream.Write(block, 0, block.Length);
    }

    private void ReadLoop()
    {
        var buf = new byte[4096];
        string reason = "closed";
        try
        {
            var stream = _port.BaseStream;
            while (!_closing)
            {
                int n;
                try
                {
                    n = stream.Read(buf, 0, buf.Length);
                }
                catch (TimeoutException)
                {
                    continue;
                }
                if (n <= 0)
                {
                    if (!_port.IsOpen)
                        break;
                    continue;
                }
                foreach (var f in _frames.Feed(buf.AsSpan(0, n)))
                    FrameReceived?.Invoke(f);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
                                       or OperationCanceledException)
        {
            reason = ex.Message;
        }
        if (!_closing)
            Disconnected?.Invoke(reason);
    }

    public void Dispose()
    {
        _closing = true;
        try { _port.Close(); } catch { /* port already gone */ }
        _reader.Join(1000);
        _port.Dispose();
    }
}
