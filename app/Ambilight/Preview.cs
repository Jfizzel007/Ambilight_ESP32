namespace Ambilight;

/// <summary>Zeigt den Monitor von vorne mit den Farben, die gerade an die LEDs gehen.</summary>
sealed class Preview : Control
{
    LedSlot[] slots = [];
    byte[] colors = [];

    public Preview() => DoubleBuffered = true;

    public void Update(LedSlot[] newSlots, byte[] newColors)
    {
        if (ReferenceEquals(newSlots, slots) && ReferenceEquals(newColors, colors)) return;
        (slots, colors) = (newSlots, newColors);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var band = Math.Max(6f, Width / 28f);
        var inner = new RectangleF(band + 2, band + 2, Width - 2 * band - 4, Height - 2 * band - 4);
        g.Clear(BackColor);
        g.FillRectangle(Brushes.Black, inner);
        for (var i = 0; i < slots.Length && i * 3 + 2 < colors.Length; i++)
        {
            var slot = slots[i];
            var cell = slot.Side is Side.Top or Side.Bottom
                ? RectangleF.FromLTRB(inner.X + slot.From * inner.Width, slot.Side == Side.Top ? 0 : inner.Bottom + 2,
                    inner.X + slot.To * inner.Width, slot.Side == Side.Top ? band : inner.Bottom + 2 + band)
                : RectangleF.FromLTRB(slot.Side == Side.Left ? 0 : inner.Right + 2, inner.Y + slot.From * inner.Height,
                    slot.Side == Side.Left ? band : inner.Right + 2 + band, inner.Y + slot.To * inner.Height);
            using var brush = new SolidBrush(Color.FromArgb(ForScreen(colors[i * 3]), ForScreen(colors[i * 3 + 1]), ForScreen(colors[i * 3 + 2])));
            g.FillRectangle(brush, cell);
        }
    }

    // LEDs leuchten im Verhältnis zum Zahlenwert, ein Monitor nicht.
    static int ForScreen(byte light) => (int)MathF.Round(255 * MathF.Pow(light / 255f, 1 / 2.2f));
}