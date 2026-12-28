using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ambilight;

public enum Corner { TopRight, TopLeft, BottomLeft, BottomRight }

/// <summary>Alle Einstellungen. Wird nie verändert, sondern immer als Ganzes ersetzt.</summary>
public sealed record Settings
{
    public bool Enabled { get; init; } = true;
    public string Monitor { get; init; } = "";

    // Anordnung, immer von vorne gesehen
    public int Top { get; init; } = 41;
    public int Right { get; init; } = 24;
    public int Bottom { get; init; } = 41;
    public int Left { get; init; } = 24;
    public Corner Start { get; init; } = Corner.TopRight;
    public bool Clockwise { get; init; }
    public int[] DisabledLeds { get; init; } = [];

    // Bild, alles in Prozent
    public int Brightness { get; init; } = 60;
    public int Saturation { get; init; } = 115;
    public int Smoothing { get; init; } = 20;
    public int Depth { get; init; } = 10;
    public int Red { get; init; } = 100;
    public int Green { get; init; } = 100;
    public int Blue { get; init; } = 100;
    public bool DetectBlackBars { get; init; } = true;

    // Ohne Begrenzung folgt die App jedem neuen Bild des Monitors.
    public bool LimitFps { get; init; }
    public int MaxFps { get; init; } = 60;

    [JsonIgnore] public int LedCount => Top + Right + Bottom + Left;

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ambilight", "settings.json");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return (JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new()).Checked();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, FilePath, overwrite: true);
    }

    Settings Checked() => this with
    {
        Monitor = Monitor ?? "",
        Top = Math.Clamp(Top, 0, 100),
        Right = Math.Clamp(Right, 0, 50),
        Bottom = Math.Clamp(Bottom, 0, 100),
        Left = Math.Clamp(Left, 0, 50),
        Start = Enum.IsDefined(Start) ? Start : Corner.TopRight,
        DisabledLeds = DisabledLeds ?? [],
        Brightness = Math.Clamp(Brightness, 0, 100),
        Saturation = Math.Clamp(Saturation, 0, 200),
        Smoothing = Math.Clamp(Smoothing, 0, 100),
        Depth = Math.Clamp(Depth, 2, 40),
        Red = Math.Clamp(Red, 0, 100),
        Green = Math.Clamp(Green, 0, 100),
        Blue = Math.Clamp(Blue, 0, 100),
        MaxFps = Math.Clamp(MaxFps, 10, 240),
    };
}