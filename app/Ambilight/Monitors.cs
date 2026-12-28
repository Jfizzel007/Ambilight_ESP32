using System.Runtime.InteropServices;

namespace Ambilight;

/// <param name="Id">Bleibt gleich, auch wenn Windows die Bildschirme neu nummeriert.</param>
/// <param name="Device">Windows-Gerätename, zum Beispiel \\.\DISPLAY1.</param>
public sealed record MonitorInfo(string Id, string Name, string Device);

public static unsafe partial class Monitors
{
    const uint OnlyActive = 2, GetSourceName = 1, GetTargetName = 2;
    const int PathSize = 72, ModeSize = 64;

    [LibraryImport("user32.dll")] private static partial int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [LibraryImport("user32.dll")] private static partial int QueryDisplayConfig(uint flags, ref uint paths, byte* path, ref uint modes, byte* mode, IntPtr topology);
    [LibraryImport("user32.dll")] private static partial int DisplayConfigGetDeviceInfo(byte* request);

    public static List<MonitorInfo> All()
    {
        var found = new List<MonitorInfo>();
        if (GetDisplayConfigBufferSizes(OnlyActive, out var pathCount, out var modeCount) != 0) return found;
        var paths = new byte[pathCount * PathSize];
        var modes = new byte[modeCount * ModeSize];
        fixed (byte* p = paths, m = modes)
        {
            if (QueryDisplayConfig(OnlyActive, ref pathCount, p, ref modeCount, m, IntPtr.Zero) != 0) return found;
            for (var i = 0; i < pathCount; i++)
            {
                byte* source = p + i * PathSize, target = source + 20;
                var device = Query(GetSourceName, 84, source, 20, 32);
                var name = Query(GetTargetName, 420, target, 36, 64);
                var id = Query(GetTargetName, 420, target, 164, 128);
                if (device.Length > 0) found.Add(new MonitorInfo(id, name.Length > 0 ? name : device, device));
            }
        }
        return found;
    }

    /// <summary>Der eingestellte Monitor. Ist keiner gewählt, der Hauptbildschirm.</summary>
    public static MonitorInfo? Find(string id)
    {
        var all = All();
        // Steckt der Monitor an einem anderen Anschluss, ändert sich seine Id. Dann zählt das gleiche Modell.
        if (id.Length > 0) return all.Find(m => m.Id == id) ?? all.Find(m => Model(m.Id) == Model(id));
        return all.Find(m => m.Device == Screen.PrimaryScreen?.DeviceName) ?? all.FirstOrDefault();
    }

    // Aufbau der Id: \\?\DISPLAY#Modell#Anschluss#...
    static string Model(string id) => id.Split('#') is [_, var model, ..] ? model : id;

    // "from" zeigt auf Adapter-Nummer (8 Byte) und Anschluss-Nummer (4 Byte).
    static string Query(uint type, int size, byte* from, int textOffset, int maxChars)
    {
        var request = stackalloc byte[size];
        new Span<byte>(request, size).Clear();
        *(uint*)request = type;
        *(uint*)(request + 4) = (uint)size;
        Buffer.MemoryCopy(from, request + 8, 12, 12);
        if (DisplayConfigGetDeviceInfo(request) != 0) return "";
        var text = new ReadOnlySpan<char>(request + textOffset, maxChars);
        var end = text.IndexOf('\0');
        return new string(end < 0 ? text : text[..end]);
    }
}