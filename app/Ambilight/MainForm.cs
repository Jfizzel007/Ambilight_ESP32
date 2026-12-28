using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Ambilight;

sealed partial class MainForm : Form
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "Ambilight";
    static readonly Guid DisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");

    [LibraryImport("user32.dll")] private static partial IntPtr RegisterPowerSettingNotification(IntPtr window, in Guid setting, uint flags);
    [LibraryImport("user32.dll")] private static partial int UnregisterPowerSettingNotification(IntPtr notification);
    [LibraryImport("user32.dll")] private static partial int DestroyIcon(IntPtr icon);

    readonly Engine engine;
    readonly NotifyIcon tray;
    readonly ToolStripMenuItem trayEnabled;
    readonly System.Windows.Forms.Timer saveTimer = new() { Interval = 500 }, previewTimer = new() { Interval = 100 }, statusTimer = new() { Interval = 1000 };
    readonly Preview preview = new() { Dock = DockStyle.Top };
    readonly Label status = new() { AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
    readonly Label total = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    readonly TextBox disabled = new() { Dock = DockStyle.Fill };
    readonly ComboBox monitor = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly ComboBox start = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly ComboBox direction = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly CheckBox corners = new() { Text = "Ecken testen", Appearance = Appearance.Button, AutoSize = true, TextAlign = ContentAlignment.MiddleCenter };

    LedSlot[] slots = [];
    IntPtr powerNotification;
    bool loading, exiting;
    long lastCaptured, lastShown, lastLost, lastLimited, lastStatus = Stopwatch.GetTimestamp();
    TimeSpan lastCpu = Environment.CpuUsage.TotalTime;

    public MainForm(Engine engine)
    {
        this.engine = engine;
        loading = true;
        var s = engine.Settings;
        slots = LedLayout.Build(s);

        Text = "Ambilight";
        Icon = DrawIcon();
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var page = new TableLayoutPanel { ColumnCount = 4, AutoSize = true, Dock = DockStyle.Fill };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        Controls.Add(page);

        preview.Height = 300;
        AddWide(page, preview);
        AddWide(page, status);

        var enabled = Check("Ambilight an", s.Enabled, on => s => s with { Enabled = on });
        AddWide(page, enabled);

        AddPair(page, "Monitor", monitor, 3);
        FillMonitors();
        monitor.DropDown += (_, _) => { loading = true; FillMonitors(); loading = false; };
        monitor.SelectedIndexChanged += (_, _) => { if (monitor.SelectedItem is MonitorChoice choice) Change(s => s with { Monitor = choice.Id }); };

        AddTitle(page, "LEDs (von vorne gesehen)");
        AddPair(page, "Oben", Number(s.Top, 100, n => s => s with { Top = n }));
        AddPair(page, "Unten", Number(s.Bottom, 100, n => s => s with { Bottom = n }));
        AddPair(page, "Links", Number(s.Left, 50, n => s => s with { Left = n }));
        AddPair(page, "Rechts", Number(s.Right, 50, n => s => s with { Right = n }));

        start.Items.AddRange(["Oben rechts", "Oben links", "Unten links", "Unten rechts"]);
        start.SelectedIndex = (int)s.Start;
        start.SelectedIndexChanged += (_, _) => Change(s => s with { Start = (Corner)start.SelectedIndex });
        AddPair(page, "Erste LED", start);
        direction.Items.AddRange(["Gegen den Uhrzeiger", "Im Uhrzeigersinn"]);
        direction.SelectedIndex = s.Clockwise ? 1 : 0;
        direction.SelectedIndexChanged += (_, _) => Change(s => s with { Clockwise = direction.SelectedIndex == 1 });
        AddPair(page, "Richtung", direction);

        disabled.Text = LedNumbers.Format(s.DisabledLeds);
        disabled.PlaceholderText = "zum Beispiel 1, 43-45";
        disabled.TextChanged += (_, _) =>
        {
            var numbers = LedNumbers.Parse(disabled.Text);
            disabled.ForeColor = numbers == null ? Color.Red : ForeColor;
            if (numbers != null) Change(s => s with { DisabledLeds = numbers });
        };
        AddPair(page, "LEDs aus (Nr.)", disabled);
        page.Controls.Add(total);
        page.Controls.Add(corners);
        corners.CheckedChanged += (_, _) => engine.ShowCorners = corners.Checked;

        AddTitle(page, "Farben");
        AddSlider(page, "Helligkeit", s.Brightness, 0, 100, n => s => s with { Brightness = n });
        AddSlider(page, "Sättigung", s.Saturation, 0, 200, n => s => s with { Saturation = n });
        AddSlider(page, "Glättung", s.Smoothing, 0, 100, n => s => s with { Smoothing = n });
        AddSlider(page, "Randtiefe", s.Depth, 2, 40, n => s => s with { Depth = n });
        AddSlider(page, "Rot", s.Red, 0, 100, n => s => s with { Red = n });
        AddSlider(page, "Grün", s.Green, 0, 100, n => s => s with { Green = n });
        AddSlider(page, "Blau", s.Blue, 0, 100, n => s => s with { Blue = n });

        AddWide(page, Check("Schwarze Balken bei Filmen überspringen", s.DetectBlackBars, on => s => s with { DetectBlackBars = on }));
        var maxFps = Number(s.MaxFps, 240, n => s => s with { MaxFps = n });
        maxFps.Minimum = 10;
        maxFps.Enabled = s.LimitFps;
        var limitFps = Check("Bildrate begrenzen (sonst wie Monitor)", s.LimitFps, on => s => s with { LimitFps = on });
        limitFps.CheckedChanged += (_, _) => maxFps.Enabled = limitFps.Checked;
        page.Controls.Add(limitFps);
        page.SetColumnSpan(limitFps, 2);
        page.Controls.Add(maxFps);
        page.Controls.Add(new Label { Text = "Bilder pro Sekunde", AutoSize = true, Anchor = AnchorStyles.Left });
        var autostart = new CheckBox { Text = "Mit Windows starten", AutoSize = true, Checked = AutostartOn() };
        autostart.CheckedChanged += (_, _) => SetAutostart(autostart.Checked);
        AddWide(page, autostart);

        trayEnabled = new ToolStripMenuItem("Ambilight an") { CheckOnClick = true, Checked = s.Enabled };
        trayEnabled.CheckedChanged += (_, _) => enabled.Checked = trayEnabled.Checked;
        enabled.CheckedChanged += (_, _) => trayEnabled.Checked = enabled.Checked;
        var menu = new ContextMenuStrip();
        menu.Items.AddRange([trayEnabled, new ToolStripMenuItem("Einstellungen", null, (_, _) => Open()), new ToolStripSeparator(),
            new ToolStripMenuItem("Beenden", null, (_, _) => { exiting = true; Application.Exit(); })]);
        tray = new NotifyIcon { Icon = Icon, Text = "Ambilight", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Open(); };

        saveTimer.Tick += (_, _) => { saveTimer.Stop(); Save(); };
        previewTimer.Tick += (_, _) => preview.Update(slots, engine.CurrentColors);
        statusTimer.Tick += (_, _) => ShowStatus();
        ShowTotal();
        loading = false;
    }

    public void Open()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    void Change(Func<Settings, Settings> edit)
    {
        if (loading) return;
        engine.Settings = edit(engine.Settings);
        slots = LedLayout.Build(engine.Settings);
        ShowTotal();
        saveTimer.Stop();
        saveTimer.Start();
    }

    void Save()
    {
        try { engine.Settings.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { status.Text = "Einstellungen nicht gespeichert: " + e.Message; }
    }

    void ShowTotal() => total.Text = $"Zusammen {engine.Settings.LedCount} LEDs";

    void ShowStatus()
    {
        var stats = engine.TakeStats();
        var captured = engine.CapturedFrames;
        using var process = Process.GetCurrentProcess();
        var now = Stopwatch.GetTimestamp();
        var seconds = Stopwatch.GetElapsedTime(lastStatus, now).TotalSeconds;
        var cpu = (process.TotalProcessorTime - lastCpu).TotalSeconds / seconds / Environment.ProcessorCount * 100;
        long screen = captured - lastCaptured, shown = stats.Shown - lastShown, lost = stats.Lost - lastLost;
        var limited = stats.Limited > lastLimited;
        (lastCaptured, lastShown, lastLost, lastLimited, lastStatus, lastCpu) = (captured, stats.Shown, stats.Lost, stats.Limited, now, process.TotalProcessorTime);

        var first = stats.Port.Length == 0 ? stats.Problem : $"ESP32 an {stats.Port}";
        if (engine.CaptureProblem.Length > 0) first += ", " + engine.CaptureProblem;
        if (limited) first += ", Helligkeit wegen Netzteil begrenzt";
        var delay = stats.Latencies.Length == 0 ? "-" : $"{stats.Latencies.Order().ElementAt(stats.Latencies.Length / 2):F0} ms";
        status.Text = $"{first}\nBildschirm {screen / seconds:F0}/s   LEDs {shown / seconds:F0}/s   Verzögerung {delay}   verloren {lost}   CPU {cpu:F1} %";
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        previewTimer.Enabled = statusTimer.Enabled = Visible;
        if (!Visible) corners.Checked = false;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Das X schließt nur das Fenster, das Ambilight läuft neben der Uhr weiter.
        if (e.CloseReason == CloseReason.UserClosing && !exiting)
        {
            e.Cancel = true;
            Hide();
        }
        if (saveTimer.Enabled) { saveTimer.Stop(); Save(); }
        base.OnFormClosing(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        powerNotification = RegisterPowerSettingNotification(Handle, DisplayState, 0);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (powerNotification != IntPtr.Zero) _ = UnregisterPowerSettingNotification(powerNotification);
        powerNotification = IntPtr.Zero;
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        const int PowerBroadcast = 0x218, SettingChanged = 0x8013;
        if (m.Msg == PowerBroadcast && m.WParam == SettingChanged && Marshal.PtrToStructure<Guid>(m.LParam) == DisplayState)
            engine.DisplayOff = Marshal.ReadInt32(m.LParam, 20) == 0;
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tray.Dispose();
            saveTimer.Dispose(); previewTimer.Dispose(); statusTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    //---------------------- Bausteine der Oberfläche ----------------------

    sealed record MonitorChoice(string Id, string Name) { public override string ToString() => Name; }

    void FillMonitors()
    {
        var wanted = engine.Settings.Monitor;
        var chosen = Monitors.Find(wanted)?.Id ?? wanted;
        monitor.Items.Clear();
        foreach (var m in Monitors.All()) monitor.Items.Add(new MonitorChoice(m.Id, m.Name));
        if (chosen.Length > 0 && !monitor.Items.Cast<MonitorChoice>().Any(c => c.Id == chosen)) monitor.Items.Add(new MonitorChoice(chosen, "Gewählter Monitor (nicht verbunden)"));
        monitor.SelectedItem = monitor.Items.Cast<MonitorChoice>().FirstOrDefault(c => c.Id == chosen);
    }

    static void AddWide(TableLayoutPanel page, Control control)
    {
        page.Controls.Add(control);
        page.SetColumnSpan(control, 4);
    }

    void AddTitle(TableLayoutPanel page, string text) =>
        AddWide(page, new Label { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 14, 3, 4) });

    static void AddPair(TableLayoutPanel page, string text, Control control, int span = 1)
    {
        page.Controls.Add(new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left });
        page.Controls.Add(control);
        page.SetColumnSpan(control, span);
    }

    CheckBox Check(string text, bool value, Func<bool, Func<Settings, Settings>> edit)
    {
        var box = new CheckBox { Text = text, AutoSize = true, Checked = value };
        box.CheckedChanged += (_, _) => Change(edit(box.Checked));
        return box;
    }

    NumericUpDown Number(int value, int max, Func<int, Func<Settings, Settings>> edit)
    {
        var box = new NumericUpDown { Maximum = max, Value = value, Dock = DockStyle.Fill };
        box.ValueChanged += (_, _) => Change(edit((int)box.Value));
        return box;
    }

    void AddSlider(TableLayoutPanel page, string text, int value, int min, int max, Func<int, Func<Settings, Settings>> edit)
    {
        var number = new Label { Text = value + " %", AutoSize = true, Anchor = AnchorStyles.Left };
        var slider = new TrackBar { Minimum = min, Maximum = max, Value = value, TickStyle = TickStyle.None, Dock = DockStyle.Fill, AutoSize = false, Height = 26, LargeChange = 5 };
        slider.ValueChanged += (_, _) =>
        {
            number.Text = slider.Value + " %";
            Change(edit(slider.Value));
        };
        AddPair(page, text, slider, 2);
        page.Controls.Add(number);
    }

    static bool AutostartOn()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunName) != null;
    }

    static void SetAutostart(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) key.SetValue(RunName, $"\"{Environment.ProcessPath}\" --versteckt");
        else key.DeleteValue(RunName, throwOnMissingValue: false);
    }

    static Icon DrawIcon()
    {
        using var image = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(image))
        {
            Color[] colors = [Color.OrangeRed, Color.Gold, Color.DodgerBlue, Color.LimeGreen];
            Rectangle[] sides = [new(4, 2, 24, 5), new(27, 6, 5, 18), new(4, 23, 24, 5), new(0, 6, 5, 18)];
            for (var i = 0; i < 4; i++) { using var brush = new SolidBrush(colors[i]); g.FillRectangle(brush, sides[i]); }
            g.FillRectangle(Brushes.Black, 5, 7, 22, 16);
        }
        var handle = image.GetHicon();
        using var borrowed = Icon.FromHandle(handle);
        var icon = (Icon)borrowed.Clone();
        _ = DestroyIcon(handle);
        return icon;
    }
}