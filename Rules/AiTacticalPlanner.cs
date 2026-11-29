using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using WarmachineClient.Api.Dto;
using WarmachineClient.Scenes.Board;

namespace WarmachineClient.Rules;

public enum AiDecisionKind
{
    AttackInPlace,
    MoveThenAttack,
    MoveOnly,
    Pass
}

public record AiDecision(
    AiDecisionKind Kind,
    Guid? TargetModelId,
    CombatActionExecutor.CombatActionKind? AttackKind,
    Spell? Spell,
    Vector2? MoveToPosition);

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
        IEnumerable<TerrainFeature> terrain)
    {
        var livingEnemies = enemies.Where(e => !e.Model.IsDestroyed).ToList();
        if (livingEnemies.Count == 0)
        {
            return new AiDecision(AiDecisionKind.Pass, null, null, null, null);
        }

        var terrainList = terrain.ToList();
        var attackerPos = new Vector2((float)attackerModel.X, (float)attackerModel.Y);
        var options = BuildAttackOptions(attackerUnit, attackerSpells);

        AttackOption? bestReachableOption = null;
        (ModelInstance Model, UnitDefinition Unit)? bestReachableTarget = null;
        var bestReachableScore = double.NegativeInfinity;

        (ModelInstance Model, UnitDefinition Unit)? bestOverallTarget = null;
        AttackOption? bestOverallOption = null;
        var bestOverallScore = double.NegativeInfinity;
        var bestOverallDistance = double.MaxValue;

        foreach (var enemy in livingEnemies)
        {
            var enemyPos = new Vector2((float)enemy.Model.X, (float)enemy.Model.Y);
            var distance = RangeCheck.DistanceInInches(attackerModel, enemy.Model);
            var effectiveHp = EffectiveRemainingHp(enemy.Model, enemy.Unit);

            foreach (var option in options)
            {
                var hitProb = HitProbability(option.ToHitStat, enemy.Unit.Defense);
                var expectedDamage = hitProb * Math.Max(0, 7 + option.Pow - enemy.Unit.Armor);
                var killScore = expectedDamage / effectiveHp;

                if (killScore > bestOverallScore ||
                    (Math.Abs(killScore - bestOverallScore) < 0.0001 && distance < bestOverallDistance))
                {
                    bestOverallScore = killScore;
                    bestOverallTarget = enemy;
                    bestOverallOption = option;
                    bestOverallDistance = distance;
                }

                var reachable = distance <= option.RangeInches &&
                                 LineOfSight.HasClearLineOfSight(attackerPos, enemyPos, terrainList);

                if (reachable && killScore > bestReachableScore)
                {
                    bestReachableScore = killScore;
                    bestReachableOption = option;
                    bestReachableTarget = enemy;
                }
            }
        }

        if (bestReachableTarget is not null && bestReachableOption is not null)
        {
            return new AiDecision(
                AiDecisionKind.AttackInPlace,
                bestReachableTarget.Value.Model.Id,
                bestReachableOption.Value.Kind,
                bestReachableOption.Value.Spell,
                null);
        }

        var target = bestOverallTarget!.Value;
        var chosenOption = bestOverallOption!.Value;
        var targetPos = new Vector2((float)target.Model.X, (float)target.Model.Y);

        var direction = targetPos - attackerPos;
        var fullDistanceMm = direction.Length();
        var rangeMm = (float)Units.ToMm(chosenOption.RangeInches);
        var moveRangeMm = (float)Units.ToMm(attackerUnit.Speed);
        var travelDistanceMm = Math.Min(moveRangeMm, Math.Max(0, fullDistanceMm - rangeMm));
        var directionNormalized = direction.Normalized();

        var destination = PickLeastThreatenedDestination(
            attackerPos, directionNormalized, travelDistanceMm, livingEnemies, target.Model.Id);

        var finalDistanceInches = Units.ToInches((targetPos - destination).Length());
        var canAttackAfterMove = finalDistanceInches <= chosenOption.RangeInches &&
                                  LineOfSight.HasClearLineOfSight(destination, targetPos, terrainList);

        return canAttackAfterMove
            ? new AiDecision(AiDecisionKind.MoveThenAttack, target.Model.Id, chosenOption.Kind, chosenOption.Spell, destination)
            : new AiDecision(AiDecisionKind.MoveOnly, target.Model.Id, null, null, destination);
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
        Vector2 directionNormalized,
        float travelDistanceMm,
        List<(ModelInstance Model, UnitDefinition Unit)> livingEnemies,
        Guid excludeTargetId)
    {
        var fractions = new[] { 1f, 0.75f, 0.5f, 0.25f, 0f };
        var bestDestination = attackerPos;
        var bestThreatCount = int.MaxValue;

        foreach (var fraction in fractions)
        {
            var candidate = attackerPos + directionNormalized * (travelDistanceMm * fraction);
            var threatCount = CountThreats(candidate, livingEnemies, excludeTargetId);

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
        Vector2 position, List<(ModelInstance Model, UnitDefinition Unit)> livingEnemies, Guid excludeModelId)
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
            var enemyPos = new Vector2((float)enemy.Model.X, (float)enemy.Model.Y);

            if ((position - enemyPos).Length() <= threatRangeMm)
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
