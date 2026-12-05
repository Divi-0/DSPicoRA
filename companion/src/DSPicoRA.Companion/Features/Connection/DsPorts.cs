using System.IO.Ports;
using System.Runtime.Versioning;
using DSPicoRA.Companion.Shared.Protocol;

namespace DSPicoRA.Companion.Features.Connection;

/// <summary>Finds the DSpico's CDC port (VID 1209 / PID 0001, a pid.codes test ID) on Windows, Linux and macOS.</summary>
public static class DsPorts
{
    public sealed record PortInfo(string Name, bool IsDsPico)
    {
        public override string ToString() => IsDsPico ? $"{Name} (DSpico)" : Name;
    }

    public static List<PortInfo> List()
    {
        var dspico = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (OperatingSystem.IsWindows())
                dspico.UnionWith(WindowsPorts());
            else if (OperatingSystem.IsLinux())
                dspico.UnionWith(LinuxPorts());
        }
        catch
        {
            // detection is a convenience; the user can still pick the port by name
        }

        var names = SerialPort.GetPortNames().ToList();
        if (OperatingSystem.IsMacOS())
        {
            // macOS lists /dev/tty.* and /dev/cu.*; cu.usbmodem* are CDC devices
            names = names.Where(n => n.Contains("/dev/cu.", StringComparison.Ordinal)).ToList();
            foreach (var n in names.Where(n => n.Contains("usbmodem", StringComparison.OrdinalIgnoreCase)))
                dspico.Add(n);
        }
        foreach (var n in dspico)
            if (!names.Contains(n, StringComparer.OrdinalIgnoreCase))
                names.Add(n);

        return names.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(n => new PortInfo(n, dspico.Contains(n)))
            .OrderByDescending(p => p.IsDsPico).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The DSpico port that is present right now, if exactly one is (otherwise the first one).</summary>
    public static string? FindDsPico() => List().FirstOrDefault(p => p.IsDsPico)?.Name;

    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> WindowsPorts()
    {
        // HKLM\SYSTEM\CurrentControlSet\Enum\USB\VID_1209&PID_0001[&MI_00]\<serial>\Device Parameters\PortName
        using var usb = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
        if (usb == null)
            yield break;
        string prefix = $"VID_{RaProtocol.UsbVid:X4}&PID_{RaProtocol.UsbPid:X4}";
        var present = new HashSet<string>(SerialPort.GetPortNames(), StringComparer.OrdinalIgnoreCase);
        foreach (var dev in usb.GetSubKeyNames().Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            using var devKey = usb.OpenSubKey(dev);
            if (devKey == null)
                continue;
            foreach (var inst in devKey.GetSubKeyNames())
            {
                using var p = devKey.OpenSubKey(inst + @"\Device Parameters");
                if (p?.GetValue("PortName") is string port && present.Contains(port))
                    yield return port;
            }
        }
    }

    private static IEnumerable<string> LinuxPorts()
    {
        const string root = "/sys/class/tty";
        if (!Directory.Exists(root))
            yield break;
        foreach (var tty in Directory.GetDirectories(root, "ttyACM*"))
        {
            // /sys/class/tty/ttyACM0/device links to the USB interface, whose uevent names the device's IDs. Not
            // device/../idVendor: .NET simplifies the path as text before the kernel follows the link, so it would read
            // /sys/class/tty/ttyACM0/idVendor, which doesn't exist.
            if (IsDsPicoInterface(ReadLines(Path.Combine(tty, "device", "uevent"))))
                yield return "/dev/" + Path.GetFileName(tty);
        }
    }

    /// <summary>
    /// Whether a USB interface's uevent (Linux sysfs) belongs to the DSpico: its PRODUCT line is
    /// &lt;idVendor&gt;/&lt;idProduct&gt;/&lt;bcdDevice&gt;, in hex without leading zeros (PRODUCT=1209/1/100).
    /// </summary>
    public static bool IsDsPicoInterface(IEnumerable<string> uevent)
    {
        const string key = "PRODUCT=";
        string? product = uevent.FirstOrDefault(l => l.StartsWith(key, StringComparison.Ordinal));
        string[] ids = product?[key.Length..].Split('/') ?? [];
        return ids.Length >= 2 &&
               int.TryParse(ids[0], System.Globalization.NumberStyles.HexNumber, null, out int vid) && vid == RaProtocol.UsbVid &&
               int.TryParse(ids[1], System.Globalization.NumberStyles.HexNumber, null, out int pid) && pid == RaProtocol.UsbPid;
    }

    private static string[] ReadLines(string path)
    {
        try { return File.ReadAllLines(path); }
        catch { return []; }
    }
}
