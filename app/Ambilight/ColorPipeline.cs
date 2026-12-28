namespace Ambilight;

/// <summary>Macht aus dem verkleinerten Bild die fertigen LED-Farben.</summary>
public sealed class ColorPipeline
{
    // Was dunkler ist, würden die LEDs nur noch als falschen Farbstich zeigen.
    const float DarkestVisible = 1.5f / 255;
    const float Reached = 0.25f / 255;

    static readonly float[] ToLight = [.. Enumerable.Range(0, 256).Select(i => i / 255f)
        .Select(v => v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f))];

    readonly BlackBars bars = new();
    Settings settings = new();
    LedSlot[] slots = [];
    bool[] disabled = [];
    float[] target = [], shown = [];

    /// <summary>Rot, Grün, Blau je LED, in der Reihenfolge des Streifens.</summary>
    public byte[] Output { get; private set; } = [];

    public void Configure(Settings newSettings)
    {
        settings = newSettings;
        slots = LedLayout.Build(settings);
        disabled = new bool[slots.Length];
        foreach (var number in settings.DisabledLeds)
            if (number >= 1 && number <= slots.Length) disabled[number - 1] = true;
        if (Output.Length == slots.Length * 3) return;
        target = new float[slots.Length * 3];
        shown = new float[slots.Length * 3];
        Output = new byte[slots.Length * 3];
    }

    /// <summary>Berechnet die Zielfarben. "now" ist eine fortlaufende Zeit in Sekunden.</summary>
    public void SetImage(ReadOnlySpan<byte> bgra, int width, int height, double now)
    {
        if (width == 0 || height == 0) return;
        if (settings.DetectBlackBars) bars.Update(bgra, width, height, now);
        else bars.Reset();

        int left = bars.Horizontal, top = bars.Vertical;
        int contentWidth = width - 2 * left, contentHeight = height - 2 * top;
        var depth = Math.Max(1, (int)MathF.Round(contentHeight * settings.Depth / 100f));

        for (var i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            int x0, x1, y0, y1;
            if (slot.Side is Side.Top or Side.Bottom)
            {
                (x0, x1) = Range(slot, left, contentWidth);
                y0 = slot.Side == Side.Top ? top : top + contentHeight - depth;
                y1 = y0 + depth;
            }
            else
            {
                (y0, y1) = Range(slot, top, contentHeight);
                x0 = slot.Side == Side.Left ? left : left + contentWidth - depth;
                x1 = x0 + depth;
            }
            if (disabled[i]) target.AsSpan(i * 3, 3).Clear();
            else SetTarget(i, bgra, width, x0, x1, y0, y1);
        }
    }

    static (int, int) Range(LedSlot slot, int start, int size)
    {
        var from = Math.Min((int)MathF.Round(slot.From * size), size - 1);
        var to = Math.Max((int)MathF.Round(slot.To * size), from + 1);
        return (start + from, start + to);
    }

    void SetTarget(int led, ReadOnlySpan<byte> bgra, int width, int x0, int x1, int y0, int y1)
    {
        float r = 0, g = 0, b = 0;
        for (var y = y0; y < y1; y++)
        {
            var row = bgra.Slice((y * width + x0) * 4, (x1 - x0) * 4);
            for (var x = 0; x < row.Length; x += 4)
            {
                b += ToLight[row[x]];
                g += ToLight[row[x + 1]];
                r += ToLight[row[x + 2]];
            }
        }
        var pixels = (x1 - x0) * (y1 - y0);
        r /= pixels; g /= pixels; b /= pixels;

        var gray = 0.2126f * r + 0.7152f * g + 0.0722f * b;
        var saturation = settings.Saturation / 100f;
        r = Math.Clamp(gray + (r - gray) * saturation, 0, 1);
        g = Math.Clamp(gray + (g - gray) * saturation, 0, 1);
        b = Math.Clamp(gray + (b - gray) * saturation, 0, 1);

        var brightness = settings.Brightness / 100f;
        r *= brightness * settings.Red / 100f;
        g *= brightness * settings.Green / 100f;
        b *= brightness * settings.Blue / 100f;
        if (Math.Max(r, Math.Max(g, b)) < DarkestVisible) r = g = b = 0;

        target[led * 3] = r;
        target[led * 3 + 1] = g;
        target[led * 3 + 2] = b;
    }

    /// <summary>
    /// Bewegt die gezeigten Farben auf die Zielfarben zu. Große Sprünge (Schnitt, Explosion) gehen fast sofort,
    /// nur kleine Änderungen werden geglättet. Ergebnis: true, wenn alle Farben angekommen sind.
    /// </summary>
    public bool Step(double seconds)
    {
        var tau = settings.Smoothing * 0.002f;   // 100 % = 0,2 Sekunden
        var done = true;
        for (var i = 0; i < target.Length; i += 3)
        {
            var distance = 0f;
            for (var c = i; c < i + 3; c++) distance = Math.Max(distance, Math.Abs(target[c] - shown[c]));
            var ledTau = tau * (1 - 0.9f * Math.Min(1, distance * 4));
            var part = distance <= Reached || ledTau <= 0 ? 1 : 1 - MathF.Exp(-(float)seconds / ledTau);
            if (part < 1) done = false;
            for (var c = i; c < i + 3; c++)
            {
                shown[c] += (target[c] - shown[c]) * part;
                Output[c] = (byte)MathF.Round(shown[c] * 255);
            }
        }
        return done;
    }
}

/// <summary>
/// Erkennt schwarze Balken (Kinofilm, 4:3-Video), damit die LEDs dort nicht einfach ausgehen.
/// Balken gelten erst, wenn sie eine Sekunde lang gleich bleiben. Dunkle Szenen lösen so nichts aus.
/// </summary>
sealed class BlackBars
{
    const byte Black = 8;
    Axis horizontal, vertical;

    /// <summary>Breite des Balkens links und rechts beziehungsweise oben und unten, in Bildpunkten des kleinen Bilds.</summary>
    public int Horizontal => horizontal.Inset;
    public int Vertical => vertical.Inset;

    public void Reset() => horizontal = vertical = default;

    public void Update(ReadOnlySpan<byte> bgra, int width, int height, double now)
    {
        // Unten zählen nur die äußeren Viertel, weil in der Mitte oft Untertitel im Balken stehen.
        int maxY = height * 30 / 100, maxX = width * 36 / 100, quarter = width / 4;
        int top = 0, bottom = 0, left = 0, right = 0;
        while (top <= maxY && IsBlack(bgra, width, 0, width, top, top + 1)) top++;
        if (top <= maxY)
        {
            while (bottom < top)
            {
                var y = height - 1 - bottom;
                if (!IsBlack(bgra, width, 0, quarter, y, y + 1) || !IsBlack(bgra, width, width - quarter, width, y, y + 1)) break;
                bottom++;
            }
            vertical.Observe(Math.Min(top, bottom), now);
        }
        while (left <= maxX && IsBlack(bgra, width, left, left + 1, 0, height)) left++;
        if (left <= maxX)
        {
            while (right < left && IsBlack(bgra, width, width - 1 - right, width - right, 0, height)) right++;
            horizontal.Observe(Math.Min(left, right), now);
        }
    }

    static bool IsBlack(ReadOnlySpan<byte> bgra, int width, int x0, int x1, int y0, int y1)
    {
        for (var y = y0; y < y1; y++)
            for (var i = (y * width + x0) * 4; i < (y * width + x1) * 4; i += 4)
                if (bgra[i] > Black || bgra[i + 1] > Black || bgra[i + 2] > Black) return false;
        return true;
    }

    struct Axis
    {
        int current, candidate;
        double since;

        // Die Grenzzeile ist halb Balken, halb Bild und zählt deshalb mit zum Balken.
        public readonly int Inset => current == 0 ? 0 : current + 1;

        public void Observe(int measured, double now)
        {
            var shrinking = measured < current;
            var continues = shrinking ? candidate < current : measured == candidate;
            if (!continues) since = now;
            candidate = measured;
            if (measured != current && now - since >= (shrinking ? 0.3 : 1.0)) current = measured;
        }
    }
}