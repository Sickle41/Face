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

            if (!HasClearLineOfSight(edgePoint, targetCenter, terrainList))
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

    public static bool HasClearLineOfSight(Vector2 from, Vector2 to, IEnumerable<TerrainFeature> terrain)
    {
        foreach (var feature in terrain)
        {
            if (!feature.BlocksLineOfSight)
            {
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
        var cx = (float)feature.X;
        var cy = (float)feature.Y;

        var topLeft = new Vector2(cx - halfWidth, cy - halfHeight);
        var topRight = new Vector2(cx + halfWidth, cy - halfHeight);
        var bottomRight = new Vector2(cx + halfWidth, cy + halfHeight);
        var bottomLeft = new Vector2(cx - halfWidth, cy + halfHeight);

        if (IsPointInRect(a, topLeft, bottomRight) || IsPointInRect(b, topLeft, bottomRight))
        {
            return true;
        }

        return SegmentsIntersect(a, b, topLeft, topRight) ||
               SegmentsIntersect(a, b, topRight, bottomRight) ||
               SegmentsIntersect(a, b, bottomRight, bottomLeft) ||
               SegmentsIntersect(a, b, bottomLeft, topLeft);
    }

    private static bool IsPointInRect(Vector2 p, Vector2 topLeft, Vector2 bottomRight) =>
        p.X >= topLeft.X && p.X <= bottomRight.X && p.Y >= topLeft.Y && p.Y <= bottomRight.Y;

    private static bool SegmentsIntersect(Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4)
    {
        var d1 = Cross(p4 - p3, p1 - p3);
        var d2 = Cross(p4 - p3, p2 - p3);
        var d3 = Cross(p2 - p1, p3 - p1);
        var d4 = Cross(p2 - p1, p4 - p1);

        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) &&
               ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
}
