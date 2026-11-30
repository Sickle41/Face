using System;
using System.Collections.Generic;
using Godot;

namespace WarmachineClient.Rules;

public static class MovementValidator
{
    public readonly record struct Obstruction(Vector2 Center, float RadiusMm, Guid ModelId);

    /// <summary>
    /// True if the straight-line move from <paramref name="from"/> to <paramref name="to"/> is clear of
    /// every other living model's base: the mover's base never overlaps another model's base at any
    /// point along the path, including the endpoint - "doesn't end overlapping" falls out of "the swept
    /// path is clear" for free, since the endpoint is just the last point on the same segment.
    /// </summary>
    public static bool IsMoveClear(
        Vector2 from, Vector2 to, float moverRadiusMm,
        IEnumerable<Obstruction> others, Guid? excludeModelId = null)
    {
        foreach (var other in others)
        {
            if (excludeModelId is Guid id && other.ModelId == id)
            {
                continue;
            }

            var combinedRadius = moverRadiusMm + other.RadiusMm;
            if (Geometry.SegmentIntersectsCircle(from, to, other.Center, combinedRadius))
            {
                return false;
            }
        }

        return true;
    }
}
