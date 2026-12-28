// Prueft Farbberechnung und LED-Anordnung mit kuenstlichen Bildern, ohne Bildschirm und ohne ESP32.
using Ambilight;
const int W = 160, H = 90;
var failed = 0;
void Check(string name, bool ok, string detail = "") { Console.WriteLine($"{(ok ? "ok    " : "FEHLER")} {name} {detail}"); if (!ok) failed++; }
byte[] Image(Func<int, int, (int r, int g, int b)> f)
{
    var p = new byte[W * H * 4];
    for (var y = 0; y < H; y++) for (var x = 0; x < W; x++) { var (r, g, b) = f(x, y); var i = (y * W + x) * 4; p[i] = (byte)b; p[i + 1] = (byte)g; p[i + 2] = (byte)r; p[i + 3] = 255; }
    return p;
}
byte[] Run(Settings s, byte[] img, double seconds = 0)
{
    var p = new ColorPipeline(); p.Configure(s);
    p.SetImage(img, W, H, 10); if (seconds > 0) for (var t = 0.0; t <= seconds; t += 0.05) p.SetImage(img, W, H, 10 + t);
    p.Step(0.01); return p.Output;
}
string At(byte[] o, int led) => $"{o[led * 3]},{o[led * 3 + 1]},{o[led * 3 + 2]}";
var plain = new Settings { Top = 42, Left = 25, Bottom = 44, Right = 25, Brightness = 100, Saturation = 100, Smoothing = 0 };

// Seiten und Laufrichtung: oben rot, links gruen, unten blau, rechts weiss-gelb
var sides = Image((x, y) => y < 9 ? (255, 0, 0) : y >= 81 ? (0, 0, 255) : x < 9 ? (0, 255, 0) : x >= 151 ? (255, 255, 0) : (0, 0, 0));
var o = Run(plain, sides);
Check("Anzahl", o.Length == 136 * 3);
Check("LED 1-42 oben rot", Enumerable.Range(0, 42).All(i => At(o, i) == "255,0,0"));
Check("links Mitte gruen", Enumerable.Range(46, 17).All(i => At(o, i) == "0,255,0"), At(o, 54));
Check("unten blau", Enumerable.Range(67, 44).All(i => At(o, i) == "0,0,255"));
Check("rechts Mitte gelb", Enumerable.Range(115, 17).All(i => At(o, i) == "255,255,0"), At(o, 123));

// Jede LED muss von der richtigen Stelle lesen: ein heller Fleck je Ecke
foreach (var (corner, cw, firstX, firstY) in new[] { (Corner.TopRight, false, 159, 0), (Corner.TopLeft, true, 0, 0), (Corner.BottomLeft, false, 0, 89), (Corner.BottomRight, true, 159, 89), (Corner.TopRight, true, 159, 0), (Corner.TopLeft, false, 0, 0), (Corner.BottomLeft, true, 0, 89), (Corner.BottomRight, false, 159, 89) })
{
    var spot = Image((x, y) => Math.Abs(x - firstX) < 3 && Math.Abs(y - firstY) < 3 ? (255, 255, 255) : (0, 0, 0));
    var r = Run(plain with { Start = corner, Clockwise = cw, DetectBlackBars = false }, spot);
    var lit = Enumerable.Range(0, r.Length / 3).Where(i => r[i * 3] > 0).ToArray();
    Check($"Start {corner} {(cw ? "im" : "gegen")} Uhrzeiger", lit.Length > 0 && lit.All(i => i < 2 || i >= 134) && lit.Contains(0) && lit.Contains(135), string.Join(" ", lit));
    var slots = LedLayout.Build(plain with { Start = corner, Clockwise = cw });
    (float x, float y) Pos(LedSlot l) => l.Side switch { Side.Top => ((l.From + l.To) / 2, 0), Side.Bottom => ((l.From + l.To) / 2, 1), Side.Left => (0, (l.From + l.To) / 2), _ => (1, (l.From + l.To) / 2) };
    var maxGap = Enumerable.Range(0, slots.Length - 1).Max(i => { var (ax, ay) = Pos(slots[i]); var (bx, by) = Pos(slots[i + 1]); return Math.Abs(ax - bx) + Math.Abs(ay - by); });
    Check("  Nachbarn liegen nebeneinander", maxGap < 0.05, $"{maxGap:F3}");
}

// Licht statt Zahlenwerte mitteln: Schachbrett schwarz/weiss = halbes Licht = 128
var board = Run(plain, Image((x, y) => (x + y) % 2 == 0 ? (255, 255, 255) : (0, 0, 0)));
Check("Mischung schwarz/weiss", Math.Abs(board[0] - 128) <= 8, At(board, 0));
Check("Grau 128 bleibt neutral", At(Run(plain with { Saturation = 200 }, Image((_, _) => (128, 128, 128))), 5) is var g && g.Split(',').Distinct().Count() == 1, g);
Check("Helligkeit 60 %", At(Run(plain with { Brightness = 60 }, Image((_, _) => (255, 255, 255))), 5) == "153,153,153");
Check("LEDs abschalten", At(Run(plain with { DisabledLeds = [1, 136] }, Image((_, _) => (255, 255, 255))), 0) == "0,0,0");
Check("Fast schwarz bleibt aus", Run(plain, Image((_, _) => (15, 15, 15))).All(v => v == 0));

// Kinofilm mit Balken: 12 Zeilen schwarz, Untertitel unten in der Mitte
var film = Image((x, y) => y < 12 || y >= 78 ? (y is > 80 and < 85 && x is > 60 and < 100 ? (255, 255, 255) : (0, 0, 0)) : (0, 200, 0));
Check("Balken: sofort noch dunkel", At(Run(plain, film), 20) == "0,0,0");
var after = Run(plain, film, 1.5);
Check("Balken: nach 1,5 s Filmfarbe oben und unten", after[20 * 3 + 1] > 100 && after[90 * 3 + 1] > 100, At(after, 20) + " / " + At(after, 90));
{
    var p = new ColorPipeline(); p.Configure(plain);
    for (var t = 0.0; t < 2; t += 0.05) p.SetImage(film, W, H, t);
    var full = Image((x, y) => y < 5 ? (255, 0, 0) : (0, 0, 255));
    for (var t = 2.0; t < 2.5; t += 0.05) p.SetImage(full, W, H, t);
    p.Step(0.01); Check("Balken weg nach 0,5 s", p.Output[20 * 3] > 50, At(p.Output, 20));
    var black = Image((_, _) => (0, 0, 0));
    for (var t = 3.0; t < 6; t += 0.05) p.SetImage(black, W, H, t);
    p.SetImage(full, W, H, 6.01); p.Step(0.01); Check("Schwarzes Bild erzeugt keine Balken", p.Output[20 * 3] > 50, At(p.Output, 20));
}
// Glaettung
{
    var p = new ColorPipeline(); p.Configure(plain with { Smoothing = 20 });
    p.SetImage(Image((_, _) => (255, 255, 255)), W, H, 0);
    var steps = 0; while (!p.Step(1 / 120.0) && steps < 1000) { steps++; if (steps == 2) Console.WriteLine($"       nach 2 Bildern (17 ms) {p.Output[0]} von 255"); }
    Check("Glaettung kommt an", p.Output[0] == 255 && steps < 60, $"{steps + 1} Schritte");
}
Check("LED-Nummern", LedNumbers.Format(LedNumbers.Parse("1, 43-45 7")!) == "1, 7, 43-45" && LedNumbers.Parse("a") == null && LedNumbers.Parse("5-2") == null && LedNumbers.Parse("")!.Length == 0);
var clock = System.Diagnostics.Stopwatch.StartNew();
{ var p = new ColorPipeline(); p.Configure(new Settings()); for (var i = 0; i < 20000; i++) { p.SetImage(film, W, H, i / 120.0); p.Step(0.008); } }
Console.WriteLine($"Rechenzeit je Bild: {clock.Elapsed.TotalMilliseconds / 20000 * 1000:F0} Mikrosekunden");
Console.WriteLine(failed == 0 ? "ALLES OK" : $"{failed} FEHLER");
return failed == 0 ? 0 : 1;