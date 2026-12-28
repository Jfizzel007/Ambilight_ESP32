using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ambilight;

/// <summary>Verbindet Bildschirm, Farbberechnung und ESP32. Wartet, bis Windows ein neues Bild meldet, statt ständig nachzusehen.</summary>
public sealed class Engine : IDisposable
{
    const int IdleTimeoutMs = 100, SmoothTimeoutMs = 8, RetryMs = 250, LostPauseMs = 20;
    const double DarkAfterSeconds = 2, LongestStepSeconds = 0.02;

    readonly Thread thread;
    readonly AutoResetEvent wake = new(false);
    readonly EspLink link = new();
    Settings settings;
    byte[] current = [];
    string captureProblem = "";
    bool showCorners, displayOff, stopping;
    long capturedFrames;

    public Engine(Settings settings)
    {
        this.settings = settings;
        thread = new Thread(Run) { IsBackground = true, Name = "Bild", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    public Settings Settings { get => Volatile.Read(ref settings); set { Volatile.Write(ref settings, value); wake.Set(); } }

    /// <summary>Zeigt statt des Bildschirminhalts jede Seite in einer eigenen Farbe.</summary>
    public bool ShowCorners { get => Volatile.Read(ref showCorners); set { Volatile.Write(ref showCorners, value); wake.Set(); } }

    /// <summary>Windows hat die Bildschirme in den Ruhezustand geschickt.</summary>
    public bool DisplayOff { get => Volatile.Read(ref displayOff); set { Volatile.Write(ref displayOff, value); wake.Set(); } }

    /// <summary>Die gerade gezeigten Farben, für die Vorschau. Nicht verändern.</summary>
    public byte[] CurrentColors => Volatile.Read(ref current);
    public string CaptureProblem => Volatile.Read(ref captureProblem);
    public long CapturedFrames => Interlocked.Read(ref capturedFrames);
    public LinkStats TakeStats() => link.TakeStats();

    void Run()
    {
        using var timer = new PreciseTimer();
        var pipeline = new ColorPipeline();
        ScreenCapture? capture = null;
        Settings? active = null;
        var converged = true;
        long lastStep = 0, nextFrame = 0, lastWorking = Stopwatch.GetTimestamp();

        while (!Volatile.Read(ref stopping))
        {
            var wanted = Settings;
            var changed = !ReferenceEquals(wanted, active);
            if (changed)
            {
                if (active != null && active.Monitor != wanted.Monitor) Close(ref capture);
                pipeline.Configure(wanted);
                active = wanted;
            }

            if (ShowCorners || !wanted.Enabled || DisplayOff)
            {
                // In dieser Zeit wird der Bildschirm gar nicht gelesen.
                Close(ref capture);
                Submit(ShowCorners ? LedLayout.CornerPattern(LedLayout.Build(wanted)) : new byte[wanted.LedCount * 3], 0);
                lastWorking = Stopwatch.GetTimestamp();
                wake.WaitOne();
                continue;
            }

            if (capture == null)
            {
                try
                {
                    var monitor = Monitors.Find(wanted.Monitor) ?? throw new InvalidOperationException("Monitor nicht gefunden");
                    capture = new ScreenCapture(monitor.Device);
                    Volatile.Write(ref captureProblem, "");
                }
                catch (Exception e) when (e is COMException or InvalidOperationException)
                {
                    // Normal bei Sperrbildschirm, Auflösungswechsel oder ausgeschaltetem Monitor
                    Volatile.Write(ref captureProblem, e.Message);
                    DarkenIfStalled(wanted, lastWorking);
                    wake.WaitOne(RetryMs);
                    continue;
                }
            }

            // Erst warten, dann lesen: So kommt auch mit Begrenzung immer das neueste Bild an, und keins bleibt hängen.
            var interval = wanted.LimitFps ? Stopwatch.Frequency / wanted.MaxFps : 0;
            if (interval > 0) timer.Wait(Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), nextFrame));

            GrabResult result;
            try { result = capture.Grab(converged ? IdleTimeoutMs : SmoothTimeoutMs); }
            catch (COMException) { result = GrabResult.Lost; }
            if (result == GrabResult.Lost)
            {
                Close(ref capture);
                DarkenIfStalled(wanted, lastWorking);
                wake.WaitOne(LostPauseMs);
                continue;
            }
            var now = Stopwatch.GetTimestamp();
            lastWorking = now;
            nextFrame = (now - nextFrame < interval ? nextFrame : now) + interval;
            if (result == GrabResult.NewFrame) Interlocked.Increment(ref capturedFrames);

            // Auch ohne neues Bild gelegentlich rechnen: So werden Balken auch bei einem Standbild erkannt.
            if (result == GrabResult.NewFrame || changed || converged)
                pipeline.SetImage(capture.Pixels, capture.Width, capture.Height, (double)now / Stopwatch.Frequency);

            // Nach einer Pause zählt nur ein Bild lang, sonst würde der erste Schritt springen.
            var longest = Math.Max(LongestStepSeconds, (double)interval / Stopwatch.Frequency);
            converged = pipeline.Step(Math.Min(Stopwatch.GetElapsedTime(lastStep, now).TotalSeconds, longest));
            lastStep = now;
            Submit(pipeline.Output, result == GrabResult.NewFrame ? capture.PresentTime : 0);
        }
        Close(ref capture);
    }

    /// <summary>Kommt länger kein Bild, sollen nicht die letzten Farben stehen bleiben.</summary>
    void DarkenIfStalled(Settings wanted, long lastWorking)
    {
        if (Stopwatch.GetElapsedTime(lastWorking).TotalSeconds > DarkAfterSeconds) Submit(new byte[wanted.LedCount * 3], 0);
    }

    void Submit(ReadOnlySpan<byte> colors, long presentTime)
    {
        if (colors.SequenceEqual(current)) return;
        Volatile.Write(ref current, colors.ToArray());
        link.Show(colors, presentTime);
    }

    static void Close(ref ScreenCapture? capture)
    {
        capture?.Dispose();
        capture = null;
    }

    public void Dispose()
    {
        Volatile.Write(ref stopping, true);
        wake.Set();
        thread.Join(2000);
        link.Dispose();
    }
}