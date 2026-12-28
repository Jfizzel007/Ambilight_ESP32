using System.Diagnostics;
using System.Globalization;

namespace Ambilight;

static class Program
{
    /// <summary>
    /// Ohne Angaben: Fenster zeigen. --versteckt: nur Symbol neben der Uhr.
    /// --messen Sekunden Datei: ohne Fenster laufen und die Messwerte in die Datei schreiben.
    /// </summary>
    [STAThread]
    static int Main(string[] args)
    {
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Ambilight.Zeigen", out var isFirst);
        if (!isFirst)
        {
            showSignal.Set();   // läuft schon: dort das Fenster öffnen
            return 1;
        }
        if (args is ["--messen", var seconds, var file])
        {
            Measure(int.Parse(seconds, CultureInfo.InvariantCulture), file);
            return 0;
        }

        Application.SetColorMode(SystemColorMode.System);
        ApplicationConfiguration.Initialize();
        using var engine = new Engine(WithFixedMonitor(Settings.Load()));
        using var form = new MainForm(engine);
        _ = form.Handle;   // Fenster anlegen, damit Windows-Meldungen auch versteckt ankommen
        var waiting = ThreadPool.RegisterWaitForSingleObject(showSignal, (_, _) => form.BeginInvoke(form.Open), null, Timeout.Infinite, false);
        if (args is not ["--versteckt"]) form.Open();
        Application.Run();
        waiting.Unregister(null);
        return 0;
    }

    /// <summary>Merkt sich den Monitor beim ersten Start. Sonst würde ein anderer einspringen, sobald dieser ausgeschaltet ist.</summary>
    static Settings WithFixedMonitor(Settings settings)
    {
        if (settings.Monitor.Length > 0 || Monitors.Find("") is not { } found) return settings;
        settings = settings with { Monitor = found.Id };
        try { settings.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return settings;
    }

    static void Measure(int seconds, string file)
    {
        using var process = Process.GetCurrentProcess();
        using var engine = new Engine(Settings.Load());
        using var output = new StreamWriter(file);
        output.WriteLine("Sekunde; Bildschirm/s; LEDs/s; verloren; Verzoegerung Mitte; 95 %; max; CPU %; Speicher MB; Zustand");
        long captured = 0, shown = 0, lost = 0;
        var clock = Stopwatch.StartNew();
        var all = new List<double>();
        process.Refresh();
        var cpu = process.TotalProcessorTime;
        for (var second = 1; second <= seconds; second++)
        {
            Thread.Sleep(Math.Max(0, second * 1000 - (int)clock.ElapsedMilliseconds));
            var stats = engine.TakeStats();
            process.Refresh();
            var used = (process.TotalProcessorTime - cpu).TotalSeconds / Environment.ProcessorCount * 100;
            output.WriteLine(string.Join("; ", second, engine.CapturedFrames - captured, stats.Shown - shown, stats.Lost - lost, Spread(stats.Latencies),
                used.ToString("F2"), process.PrivateMemorySize64 >> 20, stats.Port + stats.Problem + " " + engine.CaptureProblem));
            (captured, shown, lost, cpu) = (engine.CapturedFrames, stats.Shown, stats.Lost, process.TotalProcessorTime);
            all.AddRange(stats.Latencies);
        }
        output.WriteLine($"Gesamt: {captured} Bilder gelesen, {shown} gezeigt, {lost} verloren, Verzoegerung {Spread([.. all])}");
    }

    static string Spread(double[] values)
    {
        if (values.Length == 0) return "-; -; -";
        Array.Sort(values);
        return $"{values[values.Length / 2]:F1}; {values[(int)(values.Length * 0.95)]:F1}; {values[^1]:F1}";
    }
}