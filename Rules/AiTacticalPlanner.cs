using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using WarmachineClient.Api.Dto;
using WarmachineClient.Scenes.Board;

namespace WarmachineClient.Rules;

/// <summary>
/// One model's full activation: an optional move (null = stay put) and, separately, an optional combat
/// action against <see cref="TargetModelId"/> (<see cref="AttackKind"/> null = forfeit the combat
/// action - either there's nothing to attack, or the move alone couldn't reach anything). Both halves
/// are resolved together for a single "Next AI Action" press, matching one full activation under the
/// rules rather than splitting move and combat action across separate presses.
/// </summary>
public record AiDecision(
    Vector2? MoveToPosition,
    Guid? TargetModelId,
    CombatActionExecutor.CombatActionKind? AttackKind,
    Spell? Spell,
    bool IsCharge = false,
    bool IsAim = false,
    bool ChargeGrantsBonus = false);

/// <summary>
/// Decides one model's activation for an AI-controlled participant: who to attack (favoring the
/// easiest/most valuable kill) and, if nothing is in range, where to move toward without walking into
/// an obvious multi-enemy gang-up. Straight-line movement only - no pathfinding around terrain
/// obstacles - and spell choice is limited to the attacker's single highest-POW spell rather than full
/// combinatorial spell evaluation. Feat usage isn't modeled.
/// </summary>
public static class AiTacticalPlanner
{
    private static readonly double[] RollProbabilities = { 1, 2, 3, 4, 5, 6, 5, 4, 3, 2, 1 };

    private readonly record struct AttackOption(
        CombatActionExecutor.CombatActionKind Kind, Spell? Spell, int ToHitStat, int Pow, double RangeInches);

    public static AiDecision Decide(
        ModelInstance attackerModel,
        UnitDefinition attackerUnit,
        IReadOnlyList<Spell> attackerSpells,
        IReadOnlyList<(ModelInstance Model, UnitDefinition Unit)> enemies,
        IReadOnlyList<(ModelInstance Model, UnitDefinition Unit)> allOtherModels,
        IEnumerable<TerrainFeature> terrain)
    {
        var livingEnemies = enemies.Where(e => !e.Model.IsDestroyed).ToList();
        if (livingEnemies.Count == 0)
        {
            return new AiDecision(null, null, null, null);
        }

        var terrainList = terrain.ToList();
        var attackerPos = new Vector2((float)attackerModel.X, (float)attackerModel.Y);
        var attackerRadiusMm = (float)Units.BaseRadiusMm(attackerUnit.BaseSize);
        var moveRangeMm = (float)Units.ToMm(attackerUnit.Speed);
        var options = BuildAttackOptions(attackerUnit, attackerSpells);

        var livingOthers = allOtherModels
            .Where(m => !m.Model.IsDestroyed && m.Model.Id != attackerModel.Id)
            .ToList();

        // An enemy engageable this activation (in range right now, or reachable by moving no further
        // than this model's full movement) always wins over a higher-value target that can't actually
        // be hit this turn - closing on a "juicier" but unreachable target wastes the whole activation.
        AttackOption? bestReachableOption = null;
        (ModelInstance Model, UnitDefinition Unit)? bestReachableTarget = null;
        var bestReachableScore = double.NegativeInfinity;
        var bestReachableTravelMm = 0f;
        var bestReachableDestination = attackerPos;

        // Fallback when nothing is engageable this activation: close distance toward the best-value
        // target for a future turn.
        (ModelInstance Model, UnitDefinition Unit)? bestOverallTarget = null;
        AttackOption? bestOverallOption = null;
        var bestOverallScore = double.NegativeInfinity;
        var bestOverallDistance = double.MaxValue;

        foreach (var enemy in livingEnemies)
        {
            var enemyPos = new Vector2((float)enemy.Model.X, (float)enemy.Model.Y);
            var centerDistanceMm = (enemyPos - attackerPos).Length();
            var targetRadiusMm = (float)Units.BaseRadiusMm(enemy.Unit.BaseSize);
            var edgeDistanceInches = RangeCheck.DistanceInInches(attackerModel, attackerUnit, enemy.Model, enemy.Unit);
            var effectiveHp = EffectiveRemainingHp(enemy.Model, enemy.Unit);
            var blockersForEnemy = BuildBlockers(livingOthers, enemy.Model.Id);
            var obstructionsForEnemy = BuildObstructions(livingOthers, enemy.Model.Id);

            foreach (var option in options)
            {
                if (!CanEverDamage(option.Pow, enemy.Unit.Armor))
                {
                    continue;
                }

                var hitProb = HitProbability(option.ToHitStat, enemy.Unit.Defense);
                var expectedDamage = hitProb * Math.Max(0, 7 + option.Pow - enemy.Unit.Armor);
                var killScore = expectedDamage / effectiveHp;

                if (killScore > bestOverallScore ||
                    (Math.Abs(killScore - bestOverallScore) < 0.0001 && edgeDistanceInches < bestOverallDistance))
                {
                    bestOverallScore = killScore;
                    bestOverallTarget = enemy;
                    bestOverallOption = option;
                    bestOverallDistance = edgeDistanceInches;
                }

                var desiredCenterDistanceMm = (float)Units.ToMm(option.RangeInches) + attackerRadiusMm + targetRadiusMm;
                var travelNeededMm = Math.Max(0, centerDistanceMm - desiredCenterDistanceMm);

                if (travelNeededMm > moveRangeMm)
                {
                    continue;
                }

                var directionToEnemy = centerDistanceMm > 0.0001f ? (enemyPos - attackerPos) / centerDistanceMm : Vector2.Zero;
                var projectedPosition = attackerPos + directionToEnemy * travelNeededMm;

                if (!MovementValidator.IsMoveClear(attackerPos, projectedPosition, attackerRadiusMm, obstructionsForEnemy))
                {
                    continue;
                }

                if (!LineOfSight.FindClearSightLine(projectedPosition, attackerRadiusMm, enemyPos, enemy.Unit.BaseSize, terrainList, blockersForEnemy).HasLineOfSight)
                {
                    continue;
                }

                if (killScore > bestReachableScore)
                {
                    bestReachableScore = killScore;
                    bestReachableOption = option;
                    bestReachableTarget = enemy;
                    bestReachableTravelMm = travelNeededMm;
                    bestReachableDestination = projectedPosition;
                }
            }
        }

        // A unit whose melee weapon out-POWs its ranged weapon (or has none) prefers charging a target
        // it would otherwise just advance into - the charge is strictly better (same destination, plus
        // a bonus damage die) whenever it's legal. Charge legality is checked from the attacker's actual
        // current position (as the real rules require declaring the charge before moving), which is
        // stricter than the reachable-scan's "line of sight from the destination" check above, so this
        // can still fail even though the plain-move engagement already succeeded.
        if (bestReachableTarget is not null && bestReachableOption is not null &&
            bestReachableOption.Value.Kind == CombatActionExecutor.CombatActionKind.Melee &&
            bestReachableTravelMm > 0 &&
            PrefersCharge(attackerUnit))
        {
            var chargeTarget = bestReachableTarget.Value;
            var chargeTargetPos = new Vector2((float)chargeTarget.Model.X, (float)chargeTarget.Model.Y);
            var chargeTargetRadiusMm = (float)Units.BaseRadiusMm(chargeTarget.Unit.BaseSize);

            var chargeResult = ChargeMath.Evaluate(
                attackerPos, attackerRadiusMm, attackerUnit.MeleeWeaponRange, attackerUnit.Speed + 3,
                chargeTargetPos, chargeTargetRadiusMm, chargeTarget.Unit.BaseSize,
                terrainList, BuildBlockers(livingOthers, chargeTarget.Model.Id), BuildObstructions(livingOthers, chargeTarget.Model.Id));

            if (chargeResult.Legal)
            {
                return new AiDecision(
                    chargeResult.Destination,
                    chargeTarget.Model.Id,
                    CombatActionExecutor.CombatActionKind.Melee,
                    null,
                    IsCharge: true,
                    ChargeGrantsBonus: chargeResult.BonusEligible);
            }
        }

        if (bestReachableTarget is not null && bestReachableOption is not null)
        {
            // Already in range: attack without moving. Otherwise move exactly far enough to engage -
            // once an attack this activation is guaranteed, there's no reason to hold back any of the
            // required approach for safety, unlike the "just closing distance" fallback below.
            var moveToPosition = bestReachableTravelMm > 0 ? bestReachableDestination : (Vector2?)null;

            // Ranged already won out over melee by expected damage (that's how it became the best
            // reachable option) - if no movement is needed to use it, forfeiting the move for Aim's +2
            // only adds more expected damage on top, for free. Aim is incompatible with moving at all,
            // so this never applies when travel is required to reach range.
            var isAim = bestReachableOption.Value.Kind == CombatActionExecutor.CombatActionKind.Ranged &&
                        bestReachableTravelMm <= 0f;

            return new AiDecision(
                moveToPosition,
                bestReachableTarget.Value.Model.Id,
                bestReachableOption.Value.Kind,
                bestReachableOption.Value.Spell,
                IsAim: isAim);
        }

        // Nothing engageable this activation via normal movement - try charging a target within reach
        // (SPD+3) as a last resort before settling for the "just close distance" fallback below. Unlike
        // the preference above, this applies regardless of weapon stats: doing something beats nothing.
        {
            var meleeOption = options.First(o => o.Kind == CombatActionExecutor.CombatActionKind.Melee);
            (ModelInstance Model, UnitDefinition Unit)? bestChargeTarget = null;
            var bestChargeScore = double.NegativeInfinity;
            var bestChargeDestination = attackerPos;
            var bestChargeBonusEligible = false;

            foreach (var enemy in livingEnemies)
            {
                if (!CanEverDamage(meleeOption.Pow, enemy.Unit.Armor))
                {
                    continue;
                }

                var enemyPos = new Vector2((float)enemy.Model.X, (float)enemy.Model.Y);
                var targetRadiusMm = (float)Units.BaseRadiusMm(enemy.Unit.BaseSize);

                var chargeResult = ChargeMath.Evaluate(
                    attackerPos, attackerRadiusMm, attackerUnit.MeleeWeaponRange, attackerUnit.Speed + 3,
                    enemyPos, targetRadiusMm, enemy.Unit.BaseSize,
                    terrainList, BuildBlockers(livingOthers, enemy.Model.Id), BuildObstructions(livingOthers, enemy.Model.Id));

                if (!chargeResult.Legal)
                {
                    continue;
                }

                var effectiveHp = EffectiveRemainingHp(enemy.Model, enemy.Unit);
                var hitProb = HitProbability(meleeOption.ToHitStat, enemy.Unit.Defense);
                var expectedDamage = hitProb * Math.Max(0, 7 + meleeOption.Pow - enemy.Unit.Armor);
                var killScore = expectedDamage / effectiveHp;

                if (killScore > bestChargeScore)
                {
                    bestChargeScore = killScore;
                    bestChargeTarget = enemy;
                    bestChargeDestination = chargeResult.Destination;
                    bestChargeBonusEligible = chargeResult.BonusEligible;
                }
            }

            if (bestChargeTarget is not null)
            {
                return new AiDecision(
                    bestChargeDestination,
                    bestChargeTarget.Value.Model.Id,
                    CombatActionExecutor.CombatActionKind.Melee,
                    null,
                    IsCharge: true,
                    ChargeGrantsBonus: bestChargeBonusEligible);
            }
        }

        if (bestOverallTarget is null)
        {
            // Every living enemy is unhurtable by every weapon this unit has (even a max roll can't
            // exceed their Armor) - nothing productive to do, so hold position rather than "attacking"
            // something with zero chance of ever landing damage.
            return new AiDecision(null, null, null, null);
        }

        var target = bestOverallTarget!.Value;
        var chosenOption = bestOverallOption!.Value;
        var targetPos = new Vector2((float)target.Model.X, (float)target.Model.Y);
        var targetRadiusMmForFallback = (float)Units.BaseRadiusMm(target.Unit.BaseSize);

        var direction = targetPos - attackerPos;
        var fullDistanceMm = direction.Length();
        var desiredFallbackCenterDistanceMm = (float)Units.ToMm(chosenOption.RangeInches) + attackerRadiusMm + targetRadiusMmForFallback;
        var travelDistanceMm = Math.Min(moveRangeMm, Math.Max(0, fullDistanceMm - desiredFallbackCenterDistanceMm));
        var directionNormalized = direction.Normalized();

        var fallbackObstructions = BuildObstructions(livingOthers, target.Model.Id);
        var destination = PickLeastThreatenedDestination(
            attackerPos, attackerRadiusMm, directionNormalized, travelDistanceMm, livingEnemies, target.Model.Id,
            fallbackObstructions);

        var finalCenterDistanceMm = (targetPos - destination).Length();
        var finalEdgeDistanceInches = Units.ToInches(Math.Max(0, finalCenterDistanceMm - attackerRadiusMm - targetRadiusMmForFallback));
        var fallbackBlockers = BuildBlockers(livingOthers, target.Model.Id);
        var canAttackAfterMove = finalEdgeDistanceInches <= chosenOption.RangeInches &&
                                  LineOfSight.FindClearSightLine(destination, attackerRadiusMm, targetPos, target.Unit.BaseSize, terrainList, fallbackBlockers).HasLineOfSight;

        return canAttackAfterMove
            ? new AiDecision(destination, target.Model.Id, chosenOption.Kind, chosenOption.Spell)
            : new AiDecision(destination, target.Model.Id, null, null);
    }

    /// <summary>
    /// True if this unit should favor charging over a plain advance when both reach the same target:
    /// it has no ranged weapon at all, or its melee weapon out-POWs the ranged one it does have.
    /// </summary>
    private static bool PrefersCharge(UnitDefinition unit) =>
        unit.RangedWeaponRof <= 0 || unit.MeleeWeaponPow > unit.RangedWeaponPow;

    /// <summary>
    /// Hard floor for targeting: true unless even a maximum damage roll (12 + POW) could never exceed
    /// the target's Armor, i.e. there's truly zero chance of ever doing damage with this weapon. A
    /// low-but-nonzero chance still passes - this only excludes mathematically hopeless attacks.
    /// </summary>
    private static bool CanEverDamage(int pow, int armor) => 12 + pow - armor > 0;

    private static List<LosBlocker> BuildBlockers(
        List<(ModelInstance Model, UnitDefinition Unit)> others, Guid excludeTargetId)
    {
        return others
            .Where(m => m.Model.Id != excludeTargetId)
            .Select(m => new LosBlocker(
                new Vector2((float)m.Model.X, (float)m.Model.Y),
                (float)Units.BaseRadiusMm(m.Unit.BaseSize),
                m.Unit.BaseSize))
            .ToList();
    }

    private static List<MovementValidator.Obstruction> BuildObstructions(
        List<(ModelInstance Model, UnitDefinition Unit)> others, Guid excludeTargetId)
    {
        return others
            .Where(m => m.Model.Id != excludeTargetId)
            .Select(m => new MovementValidator.Obstruction(
                new Vector2((float)m.Model.X, (float)m.Model.Y),
                (float)Units.BaseRadiusMm(m.Unit.BaseSize),
                m.Model.Id))
            .ToList();
    }

    private static List<AttackOption> BuildAttackOptions(UnitDefinition attackerUnit, IReadOnlyList<Spell> attackerSpells)
    {
        var options = new List<AttackOption>
        {
            new(CombatActionExecutor.CombatActionKind.Melee, null,
                attackerUnit.MeleeAttack, attackerUnit.MeleeWeaponPow, attackerUnit.MeleeWeaponRange)
        };

        if (attackerUnit.RangedWeaponRof > 0)
        {
            options.Add(new AttackOption(CombatActionExecutor.CombatActionKind.Ranged, null,
                attackerUnit.RangedAttack, attackerUnit.RangedWeaponPow, attackerUnit.RangedWeaponRange));
        }

        if (attackerSpells.Count > 0)
        {
            var bestSpell = attackerSpells.OrderByDescending(s => s.Pow).First();
            options.Add(new AttackOption(CombatActionExecutor.CombatActionKind.Spell, bestSpell,
                attackerUnit.ArcaneAttack, bestSpell.Pow, bestSpell.Range));
        }

        return options;
    }

    private static Vector2 PickLeastThreatenedDestination(
        Vector2 attackerPos,
        float attackerRadiusMm,
        Vector2 directionNormalized,
        float travelDistanceMm,
        List<(ModelInstance Model, UnitDefinition Unit)> livingEnemies,
        Guid excludeTargetId,
        List<MovementValidator.Obstruction> obstructions)
    {
        var fractions = new[] { 1f, 0.75f, 0.5f, 0.25f, 0f };
        var bestDestination = attackerPos;
        var bestThreatCount = int.MaxValue;

        foreach (var fraction in fractions)
        {
            var candidate = attackerPos + directionNormalized * (travelDistanceMm * fraction);

            if (fraction > 0f && !MovementValidator.IsMoveClear(attackerPos, candidate, attackerRadiusMm, obstructions))
            {
                continue; // hard-blocked by another model's base
            }

            var threatCount = CountThreats(candidate, attackerRadiusMm, livingEnemies, excludeTargetId);

            if (threatCount < bestThreatCount)
            {
                bestThreatCount = threatCount;
                bestDestination = candidate;
            }

            if (threatCount < 2)
            {
                break;
            }
        }

        return bestDestination;
    }

    private static int CountThreats(
        Vector2 position, float attackerRadiusMm, List<(ModelInstance Model, UnitDefinition Unit)> livingEnemies, Guid excludeModelId)
    {
        var count = 0;
        foreach (var enemy in livingEnemies)
        {
            if (enemy.Model.Id == excludeModelId)
            {
                continue;
            }

            var threatRangeInches = Math.Max(enemy.Unit.RangedWeaponRange, enemy.Unit.MeleeWeaponRange + enemy.Unit.Speed);
            var threatRangeMm = Units.ToMm(threatRangeInches);
            var enemyRadiusMm = Units.BaseRadiusMm(enemy.Unit.BaseSize);
            var enemyPos = new Vector2((float)enemy.Model.X, (float)enemy.Model.Y);

            var edgeDistanceMm = Math.Max(0, (position - enemyPos).Length() - attackerRadiusMm - enemyRadiusMm);
            if (edgeDistanceMm <= threatRangeMm)
            {
                count++;
            }
        }

        return count;
    }

    private static double EffectiveRemainingHp(ModelInstance model, UnitDefinition unit)
    {
        if (unit.DamageColumns.Count > 0)
        {
            var totalOpen = 0;
            for (var i = 0; i < unit.DamageColumns.Count; i++)
            {
                var filled = i < model.DamageGrid.Count ? model.DamageGrid[i].BoxesFilled : 0;
                totalOpen += Math.Max(0, unit.DamageColumns[i].TotalBoxes - filled);
            }

            return Math.Max(1, totalOpen);
        }

        return Math.Max(1, unit.DamageCapacity - model.DamageTaken);
    }

    public static double HitProbability(int bonus, int defense)
    {
        var threshold = defense - bonus;
        if (threshold <= 2)
        {
            return 1.0;
        }

        if (threshold > 12)
        {
            return 0.0;
        }

        var favorable = 0.0;
        for (var total = threshold; total <= 12; total++)
        {
            favorable += RollProbabilities[total - 2];
        }

        return favorable / 36.0;
    }
}
