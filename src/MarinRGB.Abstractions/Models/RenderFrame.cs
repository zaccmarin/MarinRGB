using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace MarinRGB.Abstractions.Models;

/// <summary>
/// Strictly immutable render payload passed across bounded DropOldest channels
/// to eliminate frame tearing and buffer races between scheduler and device workers.
/// </summary>
public readonly record struct RenderFrame(
    long FrameNumber,
    DateTimeOffset TimestampUtc,
    ImmutableArray<RgbColor> Colors)
{
    public bool IsEmpty => Colors.IsDefaultOrEmpty;

    public bool HasSameColorsAs(RenderFrame other)
    {
        if (Colors.IsDefaultOrEmpty && other.Colors.IsDefaultOrEmpty) return true;
        if (Colors.IsDefaultOrEmpty || other.Colors.IsDefaultOrEmpty) return false;
        if (Colors.Length != other.Colors.Length) return false;

        for (var i = 0; i < Colors.Length; i++)
        {
            if (Colors[i] != other.Colors[i]) return false;
        }

        return true;
    }

    public static RenderFrame Uniform(long frameNumber, DateTimeOffset timestampUtc, RgbColor color, int count)
    {
        var len = Math.Max(0, count);
        if (len == 0)
        {
            return new RenderFrame(frameNumber, timestampUtc, ImmutableArray<RgbColor>.Empty);
        }

        var array = new RgbColor[len];
        Array.Fill(array, color);
        return new RenderFrame(frameNumber, timestampUtc, ImmutableCollectionsMarshal.AsImmutableArray(array));
    }
}
