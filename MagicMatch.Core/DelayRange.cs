namespace MagicMatch.Core;

/// <summary>A random wait between <see cref="Min"/> and <see cref="Max"/> (inclusive), in the caller's unit.</summary>
public readonly record struct DelayRange(int Min, int Max)
{
    public DelayRange Normalize() => Min <= Max ? this : new DelayRange(Max, Min);

    public int Next() => Random.Shared.Next(Math.Max(0, Min), Math.Max(0, Max) + 1);
}
