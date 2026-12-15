using System.Text.RegularExpressions;

namespace MagicMatch.Android;

/// <summary>A screen rectangle in device pixels, as uiautomator prints it: <c>[left,top][right,bottom]</c>.</summary>
public readonly partial record struct Bounds(int Left, int Top, int Right, int Bottom)
{
    public int CenterX => (Left + Right) / 2;
    public int CenterY => (Top + Bottom) / 2;
    public int Height => Bottom - Top;

    public static Bounds Parse(string? text)
    {
        var m = BoundsRegex().Match(text ?? "");
        return m.Success
            ? new Bounds(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value))
            : default;
    }

    [GeneratedRegex(@"\[(-?\d+),(-?\d+)\]\[(-?\d+),(-?\d+)\]")]
    private static partial Regex BoundsRegex();
}
