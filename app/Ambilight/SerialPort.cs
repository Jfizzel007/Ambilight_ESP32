using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Ambilight;

/// <summary>Direkter Zugriff auf den COM-Port des ESP32.</summary>
sealed unsafe partial class SerialPort : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Dcb
    {
        public uint Length, BaudRate, Flags;
        public ushort Reserved, XonLimit, XoffLimit;
        public byte ByteSize, Parity, StopBits, XonChar, XoffChar, ErrorChar, EofChar, EventChar;
        public ushort Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Timeouts { public uint ReadInterval, ReadMultiplier, ReadConstant, WriteMultiplier, WriteConstant; }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [LibraryImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetCommState(SafeFileHandle port, in Dcb dcb);
    [LibraryImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetCommTimeouts(SafeFileHandle port, in Timeouts timeouts);
    [LibraryImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool PurgeComm(SafeFileHandle port, uint flags);
    [LibraryImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool ReadFile(SafeFileHandle port, byte* buffer, uint size, out uint read, IntPtr overlapped);
    [LibraryImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool WriteFile(SafeFileHandle port, byte* buffer, uint size, out uint written, IntPtr overlapped);

    readonly SafeFileHandle handle;

    public SerialPort(string name, uint baud)
    {
        handle = CreateFile(@"\\.\" + name, 0xC0000000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);
        try
        {
            Check(!handle.IsInvalid);
            // Nur Bit 0 (Binärbetrieb) gesetzt: DTR und RTS bleiben aus, sonst startet das Board neu.
            Check(SetCommState(handle, new Dcb { Length = (uint)sizeof(Dcb), BaudRate = baud, Flags = 1, ByteSize = 8 }));
            // Lesen kehrt zurück, sobald etwas da ist, spätestens nach 10 ms.
            Check(SetCommTimeouts(handle, new Timeouts { ReadInterval = uint.MaxValue, ReadMultiplier = uint.MaxValue, ReadConstant = 10, WriteConstant = 200 }));
            Check(PurgeComm(handle, 0xF));
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public int Read(Span<byte> buffer)
    {
        fixed (byte* p = buffer)
        {
            Check(ReadFile(handle, p, (uint)buffer.Length, out var read, IntPtr.Zero));
            return (int)read;
        }
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        fixed (byte* p = data)
        {
            Check(WriteFile(handle, p, (uint)data.Length, out var written, IntPtr.Zero));
            if (written != data.Length) throw new IOException("USB nimmt keine Daten an");
        }
    }

    public void DiscardInput() => Check(PurgeComm(handle, 0xA));

    static void Check(bool ok)
    {
        if (!ok) throw new IOException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
    }

    public void Dispose() => handle.Dispose();

    /// <summary>Alle gerade eingesteckten Geräte mit dem USB-Chip des ESP32 (CP2102).</summary>
    public static List<string> FindEspPorts()
    {
        var ports = new List<string>();
        using var active = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        using var devices = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB\VID_10C4&PID_EA60");
        if (active == null || devices == null) return ports;
        var present = active.GetValueNames().Select(n => active.GetValue(n) as string).ToHashSet();
        foreach (var device in devices.GetSubKeyNames())
        {
            using var parameters = devices.OpenSubKey(device + @"\Device Parameters");
            if (parameters?.GetValue("PortName") is string port && present.Contains(port)) ports.Add(port);
        }
        return ports;
    }
}