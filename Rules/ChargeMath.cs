using System;
using System.Collections.Generic;
using Godot;
using WarmachineClient.Api.Dto;

namespace WarmachineClient.Rules;

public readonly record struct ChargeEvaluation(bool Legal, string? RejectionReason, Vector2 Destination, bool BonusEligible);

public static class ChargeMath
{
    public static ChargeEvaluation Evaluate(
        Vector2 attackerPos, float attackerRadiusMm, double meleeWeaponRangeInches, double chargeRangeInches,
        Vector2 targetPos, float targetRadiusMm, BaseSize targetBaseSize,
        IEnumerable<TerrainFeature> terrain, IEnumerable<LosBlocker> losBlockers,
        IEnumerable<MovementValidator.Obstruction> obstructions)
    {
        var edgeDistanceInches = Units.ToInches(Math.Max(0f, (targetPos - attackerPos).Length() - attackerRadiusMm - targetRadiusMm));
        if (edgeDistanceInches > chargeRangeInches + RangeCheck.ToleranceInches)
        {
            return new ChargeEvaluation(false, "Out of charge range.", attackerPos, false);
        }

        if (!LineOfSight.FindClearSightLine(attackerPos, attackerRadiusMm, targetPos, targetBaseSize, terrain, losBlockers).HasLineOfSight)
        {
            return new ChargeEvaluation(false, "No line of sight.", attackerPos, false);
        }

        var centerDistanceMm = (targetPos - attackerPos).Length();
        var desiredCenterDistanceMm = (float)Units.ToMm(meleeWeaponRangeInches) + attackerRadiusMm + targetRadiusMm;
        var travelMm = Math.Max(0f, centerDistanceMm - desiredCenterDistanceMm);
        var destination = attackerPos + (targetPos - attackerPos).Normalized() * travelMm;

        if (TerrainEffects.CrossesRoughTerrain(attackerPos, destination, attackerRadiusMm, terrain))
        {
            travelMm = TerrainEffects.ReduceByRoughTerrainPenalty(travelMm);
            destination = attackerPos + (targetPos - attackerPos).Normalized() * travelMm;

            var reachedCenterDistanceMm = (targetPos - destination).Length();
            var reachedEdgeDistanceInches = Units.ToInches(Math.Max(0f, reachedCenterDistanceMm - attackerRadiusMm - targetRadiusMm));
            if (reachedEdgeDistanceInches > meleeWeaponRangeInches + RangeCheck.ToleranceInches)
            {
                return new ChargeEvaluation(false, "Rough terrain slows the charge too much to reach melee range.", attackerPos, false);
            }
        }

        if (!MovementValidator.IsMoveClear(attackerPos, destination, attackerRadiusMm, obstructions))
        {
            return new ChargeEvaluation(false, "Path to target is blocked.", attackerPos, false);
        }

        var bonusEligible = travelMm >= (float)Units.ToMm(3);
        return new ChargeEvaluation(true, null, destination, bonusEligible);
    }
}
