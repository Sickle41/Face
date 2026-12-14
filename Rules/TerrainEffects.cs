using System;
using System.Collections.Generic;
using Godot;
using WarmachineClient.Api.Dto;

namespace WarmachineClient.Rules;

/// <summary>
/// Forest-specific terrain rules (concealment and rough-terrain movement). Scoped to
/// <see cref="TerrainType.Forest"/> only for now - other terrain types stay inert until their own rules
/// are defined. The partial line-of-sight-blocking rule for forests lives in <see cref="LineOfSight"/>
/// instead, since it's woven into that file's existing sampling logic.
/// </summary>
public static class TerrainEffects
{
    /// <summary>True if the circle (a model's base) lies entirely within a single forest feature.</summary>
    public static bool IsFullyInsideForest(Vector2 center, float radiusMm, IEnumerable<TerrainFeature> terrain)
    {
        foreach (var feature in terrain)
        {
            if (feature.TerrainType != TerrainType.Forest)
            {
                continue;
            }

            var featureCenter = new Vector2((float)feature.X, (float)feature.Y);
            var fullyInside = feature.Shape == TerrainShape.Circle
                ? Geometry.CircleFullyInsideCircle(center, radiusMm, featureCenter, (float)feature.Radius)
                : Geometry.CircleFullyInsideRect(center, radiusMm, featureCenter, (float)feature.Width / 2f, (float)feature.Height / 2f);

            if (fullyInside)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True if a model with the given radius, starting at <paramref name="from"/>, would begin in or pass
    /// through any forest while moving to <paramref name="to"/> - the shape is inflated by
    /// <paramref name="moverRadiusMm"/> so a model's base (not just its center point) counts as "entering".
    /// </summary>
    public static bool CrossesRoughTerrain(Vector2 from, Vector2 to, float moverRadiusMm, IEnumerable<TerrainFeature> terrain)
    {
        foreach (var feature in terrain)
        {
            if (feature.TerrainType != TerrainType.Forest)
            {
                continue;
            }

            var center = new Vector2((float)feature.X, (float)feature.Y);
            var intersects = feature.Shape == TerrainShape.Circle
                ? Geometry.SegmentIntersectsCircle(from, to, center, (float)feature.Radius + moverRadiusMm)
                : Geometry.SegmentIntersectsRect(from, to, center, (float)feature.Width / 2f + moverRadiusMm, (float)feature.Height / 2f + moverRadiusMm);

            if (intersects)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Flat rough-terrain movement penalty: -2", to a minimum of 1" - a single reduction regardless of how
    /// much terrain is crossed or how many separate patches are involved.
    /// </summary>
    public static float ReduceByRoughTerrainPenalty(float baseAllowanceMm) =>
        Math.Max((float)Units.ToMm(1), baseAllowanceMm - (float)Units.ToMm(2));

    /// <summary>
    /// The movement budget actually available for a move from <paramref name="from"/> toward
    /// <paramref name="desiredDestination"/>, given a normal (unpenalized) budget of
    /// <paramref name="fullBudgetMm"/> - reduced per <see cref="ReduceByRoughTerrainPenalty"/> if the path
    /// to the full-budget-capped point in that direction begins in or crosses rough terrain.
    /// </summary>
    public static float GetEffectiveMovementBudgetMm(
        Vector2 from, Vector2 desiredDestination, float fullBudgetMm, float moverRadiusMm, IEnumerable<TerrainFeature> terrain)
    {
        var offset = desiredDestination - from;
        var desiredDistance = offset.Length();
        var directionNormalized = desiredDistance > 0.0001f ? offset / desiredDistance : Vector2.Zero;
        var cappedDistance = Math.Min(desiredDistance, fullBudgetMm);
        var testEndpoint = from + directionNormalized * cappedDistance;

        return CrossesRoughTerrain(from, testEndpoint, moverRadiusMm, terrain)
            ? ReduceByRoughTerrainPenalty(fullBudgetMm)
            : fullBudgetMm;
    }
}
