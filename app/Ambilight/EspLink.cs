using System.Diagnostics;
using System.Text;

namespace Ambilight;

/// <param name="Port">Leer, solange kein ESP32 antwortet.</param>
/// <param name="Latencies">Millisekunden von der Anzeige auf dem Monitor bis zur Ausgabe an die LEDs, seit der letzten Abfrage.</param>
public sealed record LinkStats(string Port, string Problem, long Shown, long Lost, long Limited, double[] Latencies);

/// <summary>
/// Schickt LED-Farben an den ESP32. Es ist immer nur ein Bild unterwegs, danach folgt das jeweils neueste.
/// So kann sich nichts aufstauen, auch wenn die Leitung einmal langsamer ist.
/// </summary>
public sealed class EspLink : IDisposable
{
    const uint BaudRate = 921600;
    const int AnswerTimeoutMs = 60, KeepAliveMs = 1000, SearchEveryMs = 1000;

    readonly Thread thread;
    readonly AutoResetEvent wake = new(false);
    readonly Lock gate = new();
    readonly List<double> latencies = [];
    byte[] latest = [];
    long latestPresentTime;
    bool stopping;
    string port = "", problem = "";
    long shown, lost, limited;

    // Nur vom Sende-Thread benutzt
    readonly byte[] input = new byte[512];
    int inputPos, inputEnd;
    byte sequence;

    public EspLink()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "USB", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    /// <param name="presentTime">Anzeigezeit des Bildes für die Verzögerungsmessung, 0 = nicht messen.</param>
    public void Show(ReadOnlySpan<byte> rgb, long presentTime)
    {
        lock (gate)
        {
            latest = rgb.ToArray();
            latestPresentTime = presentTime;
        }
        wake.Set();
    }

    public LinkStats TakeStats()
    {
        lock (gate)
        {
            var stats = new LinkStats(port, problem, shown, lost, limited, [.. latencies]);
            latencies.Clear();
            return stats;
        }
    }

    void Run()
    {
        while (!Volatile.Read(ref stopping))
        {
            foreach (var name in FindPorts())
            {
                try
                {
                    using var serial = new SerialPort(name, BaudRate);
                    if (!IsAmbilight(serial)) { SetState("", $"{name} antwortet nicht"); continue; }
                    SetState(name, "");
                    wake.Set();   // aktuelles Bild sofort zeigen
                    Send(serial);
                }
                catch (IOException e) { SetState("", $"{name}: {e.Message}"); }
                if (Volatile.Read(ref stopping)) return;
            }
            if (FindPorts().Count == 0) SetState("", "ESP32 nicht angeschlossen");
            for (var waited = 0; waited < SearchEveryMs && !Volatile.Read(ref stopping); waited += 100) Thread.Sleep(100);
        }
    }

    static List<string> FindPorts()
    {
        // Wird genau in diesem Moment umgesteckt, kann das Lesen fehlschlagen. Der nächste Versuch folgt gleich.
        try { return SerialPort.FindEspPorts(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
    }

    void SetState(string newPort, string newProblem)
    {
        lock (gate) (port, problem) = (newPort, newProblem);
    }

    /// <summary>Fragt nach, ob dort wirklich unsere Firmware läuft.</summary>
    bool IsAmbilight(SerialPort serial)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            serial.DiscardInput();
            inputPos = inputEnd = 0;
            serial.Write(Packet(2, []));
            // Firmware 1: Eine Antwort von genau 64 Byte hält Windows zurück. Die Bestätigung eines dunklen Bilds schiebt sie nach.
            if (attempt > 0) serial.Write(Packet(1, new byte[3]));
            var text = new StringBuilder();
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 200)
                if (NextByte(serial) is int value && text.Append((char)value).Length >= 5 && text.ToString().Contains("AMBI;")) return true;
        }
        return false;
    }

    void Send(SerialPort serial)
    {
        while (true)
        {
            wake.WaitOne(KeepAliveMs);
            var last = Volatile.Read(ref stopping);
            byte[] rgb;
            long presentTime;
            lock (gate)
            {
                rgb = last ? new byte[latest.Length] : latest;
                presentTime = latestPresentTime;
                latestPresentTime = 0;
            }
            if (rgb.Length > 0)
            {
                serial.Write(Packet(1, rgb));
                var answer = WaitForAnswer(serial);
                lock (gate)
                {
                    if (answer == null) lost++;
                    else
                    {
                        shown++;
                        if (answer == 1) limited++;
                        if (presentTime != 0 && latencies.Count < 1000)
                            latencies.Add(Stopwatch.GetElapsedTime(presentTime).TotalMilliseconds);
                    }
                }
                // Ging das Bild verloren, gleich noch einmal schicken, statt auf das nächste zu warten.
                if (answer == null && !last) wake.Set();
            }
            if (last) return;
        }
    }

    /// <summary>Ergebnis: 1 = Helligkeit wegen Stromlimit gesenkt, 0 = normal, null = keine Antwort.</summary>
    int? WaitForAnswer(SerialPort serial)
    {
        var clock = Stopwatch.StartNew();
        var state = 0;
        while (clock.ElapsedMilliseconds < AnswerTimeoutMs)
        {
            if (NextByte(serial) is not int value) continue;
            switch (state)
            {
                case 0: state = value == 0xA5 ? 1 : 0; break;
                case 1: state = value == 0x4B ? 2 : value == 0xA5 ? 1 : 0; break;
                case 2: state = value == sequence ? 3 : 0; break;
                default: return value;
            }
        }
        return null;
    }

    int? NextByte(SerialPort serial)
    {
        if (inputPos == inputEnd)
        {
            inputPos = 0;
            inputEnd = serial.Read(input);
            if (inputEnd == 0) return null;
        }
        return input[inputPos++];
    }

    byte[] Packet(byte type, ReadOnlySpan<byte> data)
    {
        var packet = new byte[data.Length + 8];
        packet[0] = 0xA5;
        packet[1] = 0x5A;
        packet[2] = type;
        packet[3] = ++sequence;
        packet[4] = (byte)data.Length;
        packet[5] = (byte)(data.Length >> 8);
        data.CopyTo(packet.AsSpan(6));
        var crc = 0xFFFF;
        foreach (var value in packet.AsSpan(2, data.Length + 4))
        {
            crc ^= value << 8;
            for (var bit = 0; bit < 8; bit++) crc = ((crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1) & 0xFFFF;
        }
        packet[^2] = (byte)crc;
        packet[^1] = (byte)(crc >> 8);
        return packet;
    }

    /// <summary>Schaltet die LEDs aus und schließt den Port.</summary>
    public void Dispose()
    {
        Volatile.Write(ref stopping, true);
        wake.Set();
        thread.Join(2000);
    }
}