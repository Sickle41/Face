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
    bool ChargeGrantsBonus = false,
    bool IsRun = false);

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

        // Unit classification (raw POW comparison): a melee weapon that out-POWs the ranged one (or no
        // ranged weapon at all) means this model's whole activation is built around charging/closing
        // distance; otherwise it's built around positioning at ranged weapon range.
        return PrefersCharge(attackerUnit)
            ? DecideMeleeFavoring(attackerUnit, livingEnemies, livingOthers, terrainList, attackerPos, attackerRadiusMm, options)
            : DecideRangedFavoring(attackerModel, attackerUnit, livingEnemies, livingOthers, terrainList, attackerPos, attackerRadiusMm, moveRangeMm, options);
    }

    /// <summary>
    /// A melee-favoring unit's activation: charge the best damage-capable enemy within charge range
    /// (SPD+3) if any such charge is legal, otherwise Run toward the best damage-capable enemy and stop
    /// ~4" short rather than closing all the way, so a charge next turn clears the 3" minimum travel
    /// needed to earn the bonus damage die. Never falls back to the ranged weapon even if one exists -
    /// this is a deliberate simplification of the spec, which describes the two classes as complete,
    /// separate behaviors.
    /// </summary>
    private static AiDecision DecideMeleeFavoring(
        UnitDefinition attackerUnit,
        List<(ModelInstance Model, UnitDefinition Unit)> livingEnemies,
        List<(ModelInstance Model, UnitDefinition Unit)> livingOthers,
        List<TerrainFeature> terrainList,
        Vector2 attackerPos,
        float attackerRadiusMm,
        List<AttackOption> options)
    {
        var meleeOption = options.First(o => o.Kind == CombatActionExecutor.CombatActionKind.Melee);

        var chargeCandidate = FindBestChargeTarget(
            attackerPos, attackerRadiusMm, attackerUnit, meleeOption, livingEnemies, livingOthers, terrainList);

        if (chargeCandidate is not null)
        {
            return new AiDecision(
                chargeCandidate.Value.Destination,
                chargeCandidate.Value.Target.Model.Id,
                CombatActionExecutor.CombatActionKind.Melee,
                null,
                IsCharge: true,
                ChargeGrantsBonus: chargeCandidate.Value.BonusEligible);
        }

        var target = FindBestDamageCapableTarget(livingEnemies, meleeOption);
        if (target is null)
        {
            // No living enemy is damage-capable by melee at all - nothing productive to do.
            return new AiDecision(null, null, null, null);
        }

        var targetModel = target.Value;
        var targetPos = new Vector2((float)targetModel.Model.X, (float)targetModel.Model.Y);
        var targetRadiusMm = (float)Units.BaseRadiusMm(targetModel.Unit.BaseSize);

        const double standoffDistanceInches = 4.0;
        var runRangeMm = (float)Units.ToMm(attackerUnit.Speed + 5);
        var direction = targetPos - attackerPos;
        var fullDistanceMm = direction.Length();
        var desiredCenterDistanceMm = (float)Units.ToMm(standoffDistanceInches) + attackerRadiusMm + targetRadiusMm;
        var travelMm = Math.Min(runRangeMm, Math.Max(0f, fullDistanceMm - desiredCenterDistanceMm));
        var directionNormalized = direction.Normalized();

        var obstructions = BuildObstructions(livingOthers, targetModel.Model.Id);
        var destination = PickLeastThreatenedDestination(
            attackerPos, attackerRadiusMm, directionNormalized, travelMm, livingEnemies, targetModel.Model.Id, obstructions);

        var moveToPosition = travelMm > 0 ? destination : (Vector2?)null;

        return new AiDecision(moveToPosition, targetModel.Model.Id, null, null, IsRun: true);
    }

    /// <summary>
    /// A ranged-favoring unit's activation (interim implementation pending the ranged-kiting rewrite):
    /// attack the best engageable-this-activation enemy if one exists (favoring Aim when already in
    /// range and no movement is needed), otherwise try a last-resort charge within reach, otherwise just
    /// close distance toward the best-value target for a future turn.
    /// </summary>
    private static AiDecision DecideRangedFavoring(
        ModelInstance attackerModel,
        UnitDefinition attackerUnit,
        List<(ModelInstance Model, UnitDefinition Unit)> livingEnemies,
        List<(ModelInstance Model, UnitDefinition Unit)> livingOthers,
        List<TerrainFeature> terrainList,
        Vector2 attackerPos,
        float attackerRadiusMm,
        float moveRangeMm,
        List<AttackOption> options)
    {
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
        // (SPD+3) as a last resort before settling for the "just close distance" fallback below. Applies
        // regardless of weapon stats: doing something beats nothing.
        var meleeOption = options.First(o => o.Kind == CombatActionExecutor.CombatActionKind.Melee);
        var chargeCandidate = FindBestChargeTarget(
            attackerPos, attackerRadiusMm, attackerUnit, meleeOption, livingEnemies, livingOthers, terrainList);

        if (chargeCandidate is not null)
        {
            return new AiDecision(
                chargeCandidate.Value.Destination,
                chargeCandidate.Value.Target.Model.Id,
                CombatActionExecutor.CombatActionKind.Melee,
                null,
                IsCharge: true,
                ChargeGrantsBonus: chargeCandidate.Value.BonusEligible);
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

    private readonly record struct ChargeCandidate(
        (ModelInstance Model, UnitDefinition Unit) Target, Vector2 Destination, bool BonusEligible);

    /// <summary>
    /// Scans all damage-capable living enemies for the best-by-killScore legal charge (range/LOS/path,
    /// checked from the attacker's actual current position since a charge must be declared before
    /// moving), using the melee option. Null if no enemy can be legally charged this activation.
    /// </summary>
    private static ChargeCandidate? FindBestChargeTarget(
        Vector2 attackerPos,
        float attackerRadiusMm,
        UnitDefinition attackerUnit,
        AttackOption meleeOption,
        List<(ModelInstance Model, UnitDefinition Unit)> livingEnemies,
        List<(ModelInstance Model, UnitDefinition Unit)> livingOthers,
        List<TerrainFeature> terrainList)
    {
        ChargeCandidate? best = null;
        var bestScore = double.NegativeInfinity;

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

            if (killScore > bestScore)
            {
                bestScore = killScore;
                best = new ChargeCandidate(enemy, chargeResult.Destination, chargeResult.BonusEligible);
            }
        }

        return best;
    }

    /// <summary>
    /// The single best-by-killScore living enemy this option can ever damage (hard floor applied), with
    /// no reachability/range consideration - used for positioning decisions where "which target to head
    /// toward" needs an answer regardless of whether it's engageable this activation.
    /// </summary>
    private static (ModelInstance Model, UnitDefinition Unit)? FindBestDamageCapableTarget(
        List<(ModelInstance Model, UnitDefinition Unit)> livingEnemies, AttackOption option)
    {
        (ModelInstance Model, UnitDefinition Unit)? best = null;
        var bestScore = double.NegativeInfinity;

        foreach (var enemy in livingEnemies)
        {
            if (!CanEverDamage(option.Pow, enemy.Unit.Armor))
            {
                continue;
            }

            var effectiveHp = EffectiveRemainingHp(enemy.Model, enemy.Unit);
            var hitProb = HitProbability(option.ToHitStat, enemy.Unit.Defense);
            var expectedDamage = hitProb * Math.Max(0, 7 + option.Pow - enemy.Unit.Armor);
            var killScore = expectedDamage / effectiveHp;

            if (killScore > bestScore)
            {
                bestScore = killScore;
                best = enemy;
            }
        }

        return best;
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
