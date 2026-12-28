using System.Runtime.InteropServices;

namespace Ambilight;

public enum GrabResult { NewFrame, NoChange, Lost }

/// <summary>
/// Holt das Bild eines Monitors und verkleinert es auf der Grafikkarte auf 1/16 der Breite und Höhe.
/// Nur dieses winzige Bild gelangt in den Arbeitsspeicher. Es wird nichts gespeichert.
/// </summary>
public sealed unsafe partial class ScreenCapture : IDisposable
{
    const int MipLevel = 4;
    const uint FormatBgra = 87, FormatBgraSrgb = 91;
    const int WaitTimeout = unchecked((int)0x887A0027);

    static readonly Guid Factory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    static readonly Guid Output1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    static readonly Guid Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    static readonly Guid DxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");

    [LibraryImport("dxgi.dll")] private static partial int CreateDXGIFactory1(in Guid id, out void* factory);
    [LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDevice(void* adapter, int driverType, void* software, uint flags, void* levels, uint levelCount,
        uint sdk, out void* device, out int level, out void* context);

    [StructLayout(LayoutKind.Sequential)]
    struct TextureDesc { public uint Width, Height, MipLevels, ArraySize, Format, Samples, Quality, Usage, Bind, CpuAccess, Misc; }

    [StructLayout(LayoutKind.Sequential)]
    struct FrameInfo
    {
        public long LastPresentTime, LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced, ProtectedContent, PointerX, PointerY, PointerVisible;
        public uint MetadataSize, PointerShapeSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Mapped { public byte* Data; public uint RowPitch, DepthPitch; }

    void* device, context, duplication, mipTexture, mipView, staging;

    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>Das verkleinerte Bild, je Pixel vier Byte: Blau, Grün, Rot, unbenutzt.</summary>
    public byte[] Pixels { get; private set; } = [];

    /// <summary>Zeitpunkt, zu dem Windows das Bild angezeigt hat (gleiche Uhr wie Stopwatch).</summary>
    public long PresentTime { get; private set; }

    public ScreenCapture(string deviceName)
    {
        void* factory = null, adapter = null, output = null, output1 = null, dxgi = null;
        try
        {
            Check(CreateDXGIFactory1(Factory1, out factory));
            FindOutput(factory, deviceName, out adapter, out output);
            Check(D3D11CreateDevice(adapter, 0, null, 0x20, null, 0, 7, out device, out _, out context));

            // Vorrang auf der Grafikkarte, damit das winzige Bild auch neben einem Spiel sofort fertig wird.
            // Klappt das nicht, läuft es mit normalem Vorrang.
            if (Ask(device, DxgiDevice, out dxgi) >= 0)
                ((delegate* unmanaged[Stdcall]<void*, int, int>)Method(dxgi, 10))(dxgi, 7);

            Check(Ask(output, Output1, out output1));
            void* created;
            Check(((delegate* unmanaged[Stdcall]<void*, void*, void**, int>)Method(output1, 22))(output1, device, &created));
            duplication = created;
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            Release(ref dxgi); Release(ref output1); Release(ref output); Release(ref adapter); Release(ref factory);
        }
    }

    public GrabResult Grab(int timeoutMs)
    {
        FrameInfo info;
        void* resource = null, texture = null;
        var hr = ((delegate* unmanaged[Stdcall]<void*, uint, FrameInfo*, void**, int>)Method(duplication, 8))(duplication, (uint)timeoutMs, &info, &resource);
        if (hr == WaitTimeout) return GrabResult.NoChange;
        if (hr < 0) return GrabResult.Lost;
        try
        {
            if (info.LastPresentTime == 0 && mipTexture != null) return GrabResult.NoChange;   // nur die Maus hat sich bewegt
            if (Ask(resource, Texture2D, out texture) < 0) return GrabResult.Lost;
            TextureDesc desc;
            ((delegate* unmanaged[Stdcall]<void*, TextureDesc*, void>)Method(texture, 10))(texture, &desc);
            if (mipTexture == null) CreateTextures(desc.Width, desc.Height);
            ((delegate* unmanaged[Stdcall]<void*, void*, uint, uint, uint, uint, void*, uint, void*, void>)Method(context, 46))
                (context, mipTexture, 0, 0, 0, 0, texture, 0, null);
        }
        finally
        {
            Release(ref texture);
            Release(ref resource);
            ((delegate* unmanaged[Stdcall]<void*, int>)Method(duplication, 14))(duplication);
        }
        PresentTime = info.LastPresentTime;

        ((delegate* unmanaged[Stdcall]<void*, void*, void>)Method(context, 54))(context, mipView);
        ((delegate* unmanaged[Stdcall]<void*, void*, uint, uint, uint, uint, void*, uint, void*, void>)Method(context, 46))
            (context, staging, 0, 0, 0, 0, mipTexture, MipLevel, null);
        Mapped mapped;
        if (((delegate* unmanaged[Stdcall]<void*, void*, uint, uint, uint, Mapped*, int>)Method(context, 14))(context, staging, 0, 1, 0, &mapped) < 0)
            return GrabResult.Lost;
        for (var y = 0; y < Height; y++)
            new ReadOnlySpan<byte>(mapped.Data + y * mapped.RowPitch, Width * 4).CopyTo(Pixels.AsSpan(y * Width * 4));
        ((delegate* unmanaged[Stdcall]<void*, void*, uint, void>)Method(context, 15))(context, staging, 0);
        return GrabResult.NewFrame;
    }

    void CreateTextures(uint width, uint height)
    {
        // Das sRGB-Format sorgt dafür, dass die Grafikkarte Licht mittelt und nicht Zahlenwerte.
        var mips = new TextureDesc { Width = width, Height = height, MipLevels = MipLevel + 1, ArraySize = 1, Format = FormatBgraSrgb, Samples = 1, Bind = 0x28, Misc = 1 };
        mipTexture = CreateTexture(mips);
        void* view;
        Check(((delegate* unmanaged[Stdcall]<void*, void*, void*, void**, int>)Method(device, 7))(device, mipTexture, null, &view));
        mipView = view;
        Width = (int)Math.Max(1, width >> MipLevel);
        Height = (int)Math.Max(1, height >> MipLevel);
        staging = CreateTexture(new TextureDesc { Width = (uint)Width, Height = (uint)Height, MipLevels = 1, ArraySize = 1, Format = FormatBgraSrgb, Samples = 1, Usage = 3, CpuAccess = 0x20000 });
        Pixels = new byte[Width * Height * 4];
    }

    void* CreateTexture(TextureDesc desc)
    {
        void* texture;
        Check(((delegate* unmanaged[Stdcall]<void*, TextureDesc*, void*, void**, int>)Method(device, 5))(device, &desc, null, &texture));
        return texture;
    }

    static void FindOutput(void* factory, string deviceName, out void* adapter, out void* output)
    {
        var desc = stackalloc byte[96];   // DXGI_OUTPUT_DESC, beginnt mit dem Gerätenamen
        for (uint a = 0; ; a++)
        {
            void* candidate;
            if (((delegate* unmanaged[Stdcall]<void*, uint, void**, int>)Method(factory, 12))(factory, a, &candidate) < 0) break;
            for (uint o = 0; ; o++)
            {
                void* screen;
                if (((delegate* unmanaged[Stdcall]<void*, uint, void**, int>)Method(candidate, 7))(candidate, o, &screen) < 0) break;
                if (((delegate* unmanaged[Stdcall]<void*, void*, int>)Method(screen, 7))(screen, desc) >= 0 && new string((char*)desc) == deviceName)
                {
                    adapter = candidate;
                    output = screen;
                    return;
                }
                Release(ref screen);
            }
            Release(ref candidate);
        }
        throw new InvalidOperationException("Monitor nicht gefunden");
    }

    static void* Method(void* com, int index) => (*(void***)com)[index];

    static int Ask(void* com, in Guid id, out void* result)
    {
        fixed (Guid* pointer = &id)
        {
            void* found;
            var hr = ((delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)Method(com, 0))(com, pointer, &found);
            result = hr < 0 ? null : found;
            return hr;
        }
    }

    static void Release(ref void* com)
    {
        if (com != null) ((delegate* unmanaged[Stdcall]<void*, uint>)Method(com, 2))(com);
        com = null;
    }

    static void Check(int hr)
    {
        if (hr < 0) throw new COMException($"Bildschirmzugriff fehlgeschlagen (0x{hr:X8})", hr);
    }

    public void Dispose()
    {
        Release(ref staging); Release(ref mipView); Release(ref mipTexture);
        Release(ref duplication); Release(ref context); Release(ref device);
    }
}