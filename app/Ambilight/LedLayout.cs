namespace Ambilight;

public enum Side { Top, Right, Bottom, Left }

/// <summary>Position einer LED: Seite und Abschnitt auf dieser Seite (0 bis 1, von links nach rechts oder oben nach unten).</summary>
public readonly record struct LedSlot(Side Side, float From, float To);

public static class LedLayout
{
    /// <summary>Liefert die LEDs in der Reihenfolge, in der sie auf dem Streifen sitzen.</summary>
    public static LedSlot[] Build(Settings s)
    {
        // Im Uhrzeigersinn beginnt an jeder Ecke eine andere Seite, gegen den Uhrzeigersinn ebenso.
        var first = (s.Start, s.Clockwise) switch
        {
            (Corner.TopLeft, true) or (Corner.TopRight, false) => Side.Top,
            (Corner.TopRight, true) or (Corner.BottomRight, false) => Side.Right,
            (Corner.BottomRight, true) or (Corner.BottomLeft, false) => Side.Bottom,
            _ => Side.Left,
        };
        var slots = new List<LedSlot>(s.LedCount);
        for (var i = 0; i < 4; i++)
        {
            var side = (Side)(((int)first + (s.Clockwise ? i : 4 - i)) % 4);
            var count = side switch { Side.Top => s.Top, Side.Right => s.Right, Side.Bottom => s.Bottom, _ => s.Left };
            // Im Uhrzeigersinn laufen oben und rechts vorwärts, unten und links rückwärts.
            var forward = (side is Side.Top or Side.Right) == s.Clockwise;
            for (var n = 0; n < count; n++)
            {
                var place = forward ? n : count - 1 - n;
                slots.Add(new LedSlot(side, (float)place / count, (float)(place + 1) / count));
            }
        }
        return [.. slots];
    }

    /// <summary>Testbild: jede Seite eine Farbe, die erste LED jeder Seite weiß.</summary>
    public static byte[] CornerPattern(LedSlot[] slots)
    {
        const byte level = 40;
        var rgb = new byte[slots.Length * 3];
        for (var i = 0; i < slots.Length; i++)
        {
            var isFirst = i == 0 || slots[i - 1].Side != slots[i].Side;
            var (r, g, b) = isFirst ? (level, level, level) : slots[i].Side switch
            {
                Side.Top => (level, (byte)0, (byte)0),
                Side.Left => ((byte)0, level, (byte)0),
                Side.Bottom => ((byte)0, (byte)0, level),
                _ => (level, level, (byte)0),
            };
            (rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2]) = (r, g, b);
        }
        return rgb;
    }
}