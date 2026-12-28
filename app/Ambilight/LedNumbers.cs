namespace Ambilight;

/// <summary>Liest und schreibt LED-Nummern wie "1, 43-45". Die erste LED am Streifen ist Nummer 1.</summary>
public static class LedNumbers
{
    /// <summary>Ergebnis: null, wenn der Text keine gültige Liste ist.</summary>
    public static int[]? Parse(string text)
    {
        var numbers = new SortedSet<int>();
        foreach (var part in text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var ends = part.Split('-');
            if (ends.Length > 2 || !int.TryParse(ends[0], out var from) || !int.TryParse(ends[^1], out var to)) return null;
            if (from < 1 || to < from || to > 300) return null;
            for (var n = from; n <= to; n++) numbers.Add(n);
        }
        return [.. numbers];
    }

    public static string Format(int[] numbers)
    {
        var parts = new List<string>();
        for (var i = 0; i < numbers.Length; i++)
        {
            var first = i;
            while (i + 1 < numbers.Length && numbers[i + 1] == numbers[i] + 1) i++;
            parts.Add(first == i ? $"{numbers[i]}" : $"{numbers[first]}-{numbers[i]}");
        }
        return string.Join(", ", parts);
    }
}