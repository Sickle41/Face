using System.Collections.Generic;
using System.Linq;
using Godot;
using WarmachineClient.Api.Dto;

namespace WarmachineClient.Rules;

public readonly record struct LosResult(bool HasLineOfSight, Vector2? FromPoint, Vector2? ToPoint);

/// <summary>A living model that can physically block line of sight to anything its size or smaller.</summary>
public readonly record struct LosBlocker(Vector2 Center, float RadiusMm, BaseSize Size);

public static class LineOfSight
{
    /// <summary>
    /// Samples points evenly around the attacker's base perimeter and tests each for a clear line to
    /// the target's center, rather than only checking the two models' centers - a model can have line
    /// of sight from one edge of its base even when its center-to-center line is blocked. Returns the
    /// clear sample point closest to the target, if any exist. A sightline is blocked by terrain the
    /// same as before, and separately by any other living model whose base is as large or larger than
    /// the target's - a model's base can hide anything its size or smaller standing behind it, but
    /// never something bigger.
    /// </summary>
    public static LosResult FindClearSightLine(
        Vector2 attackerCenter, float attackerRadiusMm,
        Vector2 targetCenter, BaseSize targetBaseSize,
        IEnumerable<TerrainFeature> terrain,
        IEnumerable<LosBlocker> modelBlockers,
        int sampleCount = 16)
    {
        var terrainList = terrain.ToList();
        var blockerList = modelBlockers.Where(b => b.Size >= targetBaseSize).ToList();

        Vector2? bestPoint = null;
        var bestDistanceSq = float.MaxValue;

        for (var i = 0; i < sampleCount; i++)
        {
            var angle = i * Mathf.Tau / sampleCount;
            var edgePoint = attackerCenter + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * attackerRadiusMm;

            if (!HasClearLineOfSight(edgePoint, targetCenter, terrainList, targetBaseSize))
            {
                continue;
            }

            if (blockerList.Any(b => Geometry.SegmentIntersectsCircle(edgePoint, targetCenter, b.Center, b.RadiusMm)))
            {
                continue;
            }

            var distanceSq = (edgePoint - targetCenter).LengthSquared();
            if (distanceSq < bestDistanceSq)
            {
                bestDistanceSq = distanceSq;
                bestPoint = edgePoint;
            }
        }

        return new LosResult(bestPoint.HasValue, bestPoint, bestPoint.HasValue ? targetCenter : null);
    }

    /// <summary>
    /// A forest only lets a sightline pass up to 3" into or out of it when one end of the sightline is
    /// actually inside its perimeter - a model can see 3" into or out of a forest, but never completely
    /// through one (to another point also outside it) regardless of how thin it is, unless the target is
    /// Huge-based, which a forest never blocks line of sight to. Any other blocking terrain keeps the
    /// simple binary behavior.
    /// </summary>
    public static bool HasClearLineOfSight(Vector2 from, Vector2 to, IEnumerable<TerrainFeature> terrain, BaseSize? targetBaseSize = null)
    {
        foreach (var feature in terrain)
        {
            if (!feature.BlocksLineOfSight)
            {
                continue;
            }

            if (feature.TerrainType == TerrainType.Forest)
            {
                if (targetBaseSize == BaseSize.Huge)
                {
                    continue;
                }

                var center = new Vector2((float)feature.X, (float)feature.Y);
                bool fromInside, toInside, intersects;
                float forestLengthMm;

                if (feature.Shape == TerrainShape.Circle)
                {
                    var radius = (float)feature.Radius;
                    fromInside = Geometry.IsPointInCircle(from, center, radius);
                    toInside = Geometry.IsPointInCircle(to, center, radius);
                    intersects = Geometry.SegmentIntersectsCircle(from, to, center, radius);
                    forestLengthMm = Geometry.SegmentIntersectionLengthCircle(from, to, center, radius);
                }
                else
                {
                    var halfWidth = (float)feature.Width / 2f;
                    var halfHeight = (float)feature.Height / 2f;
                    fromInside = Geometry.IsPointInRect(from, center, halfWidth, halfHeight);
                    toInside = Geometry.IsPointInRect(to, center, halfWidth, halfHeight);
                    intersects = Geometry.SegmentIntersectsRect(from, to, center, halfWidth, halfHeight);
                    forestLengthMm = Geometry.SegmentIntersectionLengthRect(from, to, center, halfWidth, halfHeight);
                }

                if (!fromInside && !toInside)
                {
                    // Neither end of the sightline is inside this forest - it blocks anything beyond
                    // it entirely, no matter how thin, since neither the "into" nor "out of" allowance
                    // applies when both ends are outside.
                    if (intersects)
                    {
                        return false;
                    }

                    continue;
                }

                if (Units.ToInches(forestLengthMm) > 3.0 + RangeCheck.ToleranceInches)
                {
                    return false;
                }

                continue;
            }

            var blocked = feature.Shape == TerrainShape.Circle
                ? SegmentIntersectsCircle(from, to, feature)
                : SegmentIntersectsRect(from, to, feature);

            if (blocked)
            {
                return false;
            }
        }

        return true;
    }

    private static bool SegmentIntersectsCircle(Vector2 a, Vector2 b, TerrainFeature feature)
    {
        var center = new Vector2((float)feature.X, (float)feature.Y);
        var radius = (float)feature.Radius;

        return Geometry.SegmentIntersectsCircle(a, b, center, radius);
    }

    private static bool SegmentIntersectsRect(Vector2 a, Vector2 b, TerrainFeature feature)
    {
        var halfWidth = (float)feature.Width / 2f;
        var halfHeight = (float)feature.Height / 2f;
        var center = new Vector2((float)feature.X, (float)feature.Y);

        return Geometry.SegmentIntersectsRect(a, b, center, halfWidth, halfHeight);
    }
}
