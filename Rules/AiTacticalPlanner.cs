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
    bool IsRun = false,
    bool IsRetreating = false);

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
            : DecideRangedFavoring(attackerUnit, livingEnemies, livingOthers, terrainList, attackerPos, attackerRadiusMm, moveRangeMm, options);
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
        var directionNormalized = direction.Normalized();
        var naturalTravelMm = Math.Max(0f, fullDistanceMm - desiredCenterDistanceMm);
        var naturalDestination = attackerPos + directionNormalized * naturalTravelMm;
        var effectiveRunRangeMm = TerrainEffects.GetEffectiveMovementBudgetMm(attackerPos, naturalDestination, runRangeMm, attackerRadiusMm, terrainList);
        var travelMm = Math.Min(effectiveRunRangeMm, naturalTravelMm);

        var obstructions = BuildObstructions(livingOthers, targetModel.Model.Id);
        var destination = PickLeastThreatenedDestination(
            attackerPos, attackerRadiusMm, directionNormalized, travelMm, livingEnemies, targetModel.Model.Id, obstructions);

        var moveToPosition = travelMm > 0 ? destination : (Vector2?)null;

        return new AiDecision(moveToPosition, targetModel.Model.Id, null, null, IsRun: true);
    }

    /// <summary>
    /// A ranged-favoring unit's activation: if currently within any enemy's charge range, retreat away
    /// from the nearest such threat first (safety overrides normal positioning for the whole activation).
    /// Otherwise position at the *maximum effective range* of the ranged weapon rather than just
    /// "somewhere in range" - Aim in place if already there, Advance into range if that reaches it, Run
    /// (forfeiting the attack) if Advance alone can't, or Run as far as possible if even Run can't reach.
    /// Never falls back to the melee weapon even if one exists, mirroring the melee-favoring side's
    /// equivalent simplification.
    /// </summary>
    private static AiDecision DecideRangedFavoring(
        UnitDefinition attackerUnit,
        List<(ModelInstance Model, UnitDefinition Unit)> livingEnemies,
        List<(ModelInstance Model, UnitDefinition Unit)> livingOthers,
        List<TerrainFeature> terrainList,
        Vector2 attackerPos,
        float attackerRadiusMm,
        float moveRangeMm,
        List<AttackOption> options)
    {
        var rangedOption = options.First(o => o.Kind == CombatActionExecutor.CombatActionKind.Ranged);

        // Retreat check first, before any normal positioning: safety overrides optimal range for this
        // activation whenever the attacker is currently within an enemy's charge reach.
        (ModelInstance Model, UnitDefinition Unit)? nearestThreat = null;
        var nearestThreatDistanceMm = float.MaxValue;
        foreach (var enemy in livingEnemies)
        {
            if (!IsThreatenedByCharge(attackerPos, attackerRadiusMm, enemy))
            {
                continue;
            }

            var enemyPos = new Vector2((float)enemy.Model.X, (float)enemy.Model.Y);
            var distanceMm = (enemyPos - attackerPos).Length();
            if (distanceMm < nearestThreatDistanceMm)
            {
                nearestThreatDistanceMm = distanceMm;
                nearestThreat = enemy;
            }
        }

        if (nearestThreat is not null)
        {
            return RetreatFromThreat(
                livingEnemies, livingOthers, terrainList, attackerPos, attackerRadiusMm, moveRangeMm,
                rangedOption, nearestThreat.Value);
        }

        var runRangeMm = (float)Units.ToMm(attackerUnit.Speed + 5);
        var rankedTargets = RankDamageCapableTargets(livingEnemies, rangedOption);
        if (rankedTargets.Count == 0)
        {
            // No living enemy is damage-capable by this weapon at all - nothing productive to do.
            return new AiDecision(null, null, null, null);
        }

        foreach (var targetModel in rankedTargets)
        {
            var targetPos = new Vector2((float)targetModel.Model.X, (float)targetModel.Model.Y);
            var targetRadiusMm = (float)Units.BaseRadiusMm(targetModel.Unit.BaseSize);
            var blockers = BuildBlockers(livingOthers, targetModel.Model.Id);
            var obstructions = BuildObstructions(livingOthers, targetModel.Model.Id);

            var currentEdgeDistanceInches = Units.ToInches(Math.Max(0f, (targetPos - attackerPos).Length() - attackerRadiusMm - targetRadiusMm));
            var hasLineOfSightNow = LineOfSight.FindClearSightLine(attackerPos, attackerRadiusMm, targetPos, targetModel.Unit.BaseSize, terrainList, blockers).HasLineOfSight;
            if (currentEdgeDistanceInches <= rangedOption.RangeInches + RangeCheck.ToleranceInches && hasLineOfSightNow)
            {
                // Already at effective range with a clear shot - stay put and Aim for the free +2 to-hit.
                return new AiDecision(null, targetModel.Model.Id, CombatActionExecutor.CombatActionKind.Ranged, rangedOption.Spell, IsAim: true);
            }

            // Not in range (or blocked) yet - look for the farthest reachable position, up to the full Run
            // budget, that's both within weapon range and has a clear shot. A nearer position can clear
            // line of sight that the nominally "ideal" farthest one can't (e.g. blocking terrain).
            var directionNormalized = currentEdgeDistanceInches > 0.0001
                ? (targetPos - attackerPos).Normalized()
                : Vector2.Zero;
            var desiredCenterDistanceMm = (float)Units.ToMm(rangedOption.RangeInches) + attackerRadiusMm + targetRadiusMm;
            var idealTravelMm = Math.Max(0f, (targetPos - attackerPos).Length() - desiredCenterDistanceMm);
            var idealDestination = attackerPos + directionNormalized * idealTravelMm;
            var effectiveRunRangeMm = TerrainEffects.GetEffectiveMovementBudgetMm(attackerPos, idealDestination, runRangeMm, attackerRadiusMm, terrainList);

            var position = FindClearRangedPosition(
                attackerPos, attackerRadiusMm, targetPos, targetRadiusMm, targetModel.Unit.BaseSize,
                rangedOption.RangeInches, effectiveRunRangeMm, terrainList, blockers, obstructions, out var travelMm);

            if (position is null)
            {
                // This target can't be engaged at all this activation even with full movement - try the
                // next best target rather than giving up outright on a closer but blocked one.
                continue;
            }

            var moveToPosition = travelMm > 0.01f ? position : (Vector2?)null;
            var effectiveMoveRangeMm = TerrainEffects.GetEffectiveMovementBudgetMm(attackerPos, position.Value, moveRangeMm, attackerRadiusMm, terrainList);

            return travelMm <= effectiveMoveRangeMm
                ? new AiDecision(moveToPosition, targetModel.Model.Id, CombatActionExecutor.CombatActionKind.Ranged, rangedOption.Spell)
                : new AiDecision(moveToPosition, targetModel.Model.Id, null, null, IsRun: true);
        }

        // No living enemy can be engaged at all this activation, even partially - close distance toward
        // the best-value target for a future turn, same spirit as the other "do something" fallbacks.
        var fallbackTarget = rankedTargets[0];
        var fallbackTargetPos = new Vector2((float)fallbackTarget.Model.X, (float)fallbackTarget.Model.Y);
        var fallbackTargetRadiusMm = (float)Units.BaseRadiusMm(fallbackTarget.Unit.BaseSize);
        var fallbackDirection = fallbackTargetPos - attackerPos;
        var fallbackFullDistanceMm = fallbackDirection.Length();
        var fallbackDesiredCenterDistanceMm = (float)Units.ToMm(rangedOption.RangeInches) + attackerRadiusMm + fallbackTargetRadiusMm;
        var fallbackDirectionNormalized = fallbackDirection.Normalized();
        var fallbackNaturalTravelMm = Math.Max(0f, fallbackFullDistanceMm - fallbackDesiredCenterDistanceMm);
        var fallbackNaturalDestination = attackerPos + fallbackDirectionNormalized * fallbackNaturalTravelMm;
        var effectiveFallbackMoveRangeMm = TerrainEffects.GetEffectiveMovementBudgetMm(attackerPos, fallbackNaturalDestination, moveRangeMm, attackerRadiusMm, terrainList);
        var fallbackTravelMm = Math.Min(effectiveFallbackMoveRangeMm, fallbackNaturalTravelMm);
        var fallbackObstructions = BuildObstructions(livingOthers, fallbackTarget.Model.Id);
        var fallbackDestination = PickLeastThreatenedDestination(
            attackerPos, attackerRadiusMm, fallbackDirectionNormalized, fallbackTravelMm, livingEnemies, fallbackTarget.Model.Id,
            fallbackObstructions);
        var fallbackMoveToPosition = fallbackTravelMm > 0f ? fallbackDestination : (Vector2?)null;

        return new AiDecision(fallbackMoveToPosition, fallbackTarget.Model.Id, null, null);
    }

    /// <summary>
    /// Finds the farthest reachable position (up to <paramref name="maxTravelMm"/>) that is both within
    /// weapon range and has clear line of sight to the target, sampling from the "ideal" max-effective-
    /// range stopping point progressively closer. A nearer position can clear line of sight that a
    /// farther, nominally safer one can't (e.g. standing inside blocking terrain) - still straight-line
    /// only, so this doesn't route around terrain, only tries closer points along the same approach line.
    /// Returns null if no such position exists within the budget.
    /// </summary>
    private static Vector2? FindClearRangedPosition(
        Vector2 attackerPos, float attackerRadiusMm, Vector2 targetPos, float targetRadiusMm, BaseSize targetBaseSize,
        double rangeInches, float maxTravelMm,
        List<TerrainFeature> terrainList, List<LosBlocker> blockers, List<MovementValidator.Obstruction> obstructions,
        out float travelMm)
    {
        var fullDistanceMm = (targetPos - attackerPos).Length();
        var directionNormalized = fullDistanceMm > 0.0001f ? (targetPos - attackerPos) / fullDistanceMm : Vector2.Zero;
        var desiredCenterDistanceMm = (float)Units.ToMm(rangeInches) + attackerRadiusMm + targetRadiusMm;
        var idealTravelMm = Math.Min(maxTravelMm, Math.Max(0f, fullDistanceMm - desiredCenterDistanceMm));

        const int sampleCount = 10;
        for (var i = 0; i <= sampleCount; i++)
        {
            var fraction = i / (float)sampleCount;
            var candidateTravelMm = idealTravelMm + (maxTravelMm - idealTravelMm) * fraction;
            var candidate = attackerPos + directionNormalized * candidateTravelMm;

            if (candidateTravelMm > 0f && !MovementValidator.IsMoveClear(attackerPos, candidate, attackerRadiusMm, obstructions))
            {
                continue; // hard-blocked by another model's base partway along the approach
            }

            if (!LineOfSight.FindClearSightLine(candidate, attackerRadiusMm, targetPos, targetBaseSize, terrainList, blockers).HasLineOfSight)
            {
                continue;
            }

            travelMm = candidateTravelMm;
            return candidate;
        }

        travelMm = 0f;
        return null;
    }

    /// <summary>
    /// Moves directly away from <paramref name="threat"/> up to the Advance budget (not Run - the combat
    /// action is still needed this turn), then attacks the best damage-capable ranged target only if the
    /// retreat happens to leave it in range with clear line of sight.
    /// </summary>
    private static AiDecision RetreatFromThreat(
        List<(ModelInstance Model, UnitDefinition Unit)> livingEnemies,
        List<(ModelInstance Model, UnitDefinition Unit)> livingOthers,
        List<TerrainFeature> terrainList,
        Vector2 attackerPos,
        float attackerRadiusMm,
        float moveRangeMm,
        AttackOption rangedOption,
        (ModelInstance Model, UnitDefinition Unit) threat)
    {
        var threatPos = new Vector2((float)threat.Model.X, (float)threat.Model.Y);
        var fleeDirectionNormalized = (attackerPos - threatPos).Normalized();
        var fleeObstructions = BuildObstructions(livingOthers, Guid.Empty);
        var fleeDesiredDestination = attackerPos + fleeDirectionNormalized * moveRangeMm;
        var effectiveMoveRangeMm = TerrainEffects.GetEffectiveMovementBudgetMm(attackerPos, fleeDesiredDestination, moveRangeMm, attackerRadiusMm, terrainList);
        var fleeDestination = PickLeastThreatenedDestination(
            attackerPos, attackerRadiusMm, fleeDirectionNormalized, effectiveMoveRangeMm, livingEnemies, Guid.Empty, fleeObstructions);
        var moveToPosition = (fleeDestination - attackerPos).Length() > 0.01f ? fleeDestination : (Vector2?)null;

        var rangedTarget = FindBestDamageCapableTarget(livingEnemies, rangedOption);
        if (rangedTarget is null)
        {
            // Nothing this weapon can ever damage, but fleeing the charge threat is still worthwhile -
            // orient the decision around the threat itself (TargetModelId must be set for the move to
            // actually execute), with no attack this activation.
            return new AiDecision(moveToPosition, threat.Model.Id, null, null, IsRetreating: true);
        }

        var targetModel = rangedTarget.Value;
        var targetPos = new Vector2((float)targetModel.Model.X, (float)targetModel.Model.Y);
        var targetRadiusMm = (float)Units.BaseRadiusMm(targetModel.Unit.BaseSize);
        var edgeDistanceInches = Units.ToInches(Math.Max(0f, (targetPos - fleeDestination).Length() - attackerRadiusMm - targetRadiusMm));
        var blockers = BuildBlockers(livingOthers, targetModel.Model.Id);
        var hasLineOfSight = LineOfSight.FindClearSightLine(fleeDestination, attackerRadiusMm, targetPos, targetModel.Unit.BaseSize, terrainList, blockers).HasLineOfSight;
        var canAttack = edgeDistanceInches <= rangedOption.RangeInches + RangeCheck.ToleranceInches && hasLineOfSight;

        return canAttack
            ? new AiDecision(moveToPosition, targetModel.Model.Id, CombatActionExecutor.CombatActionKind.Ranged, rangedOption.Spell, IsRetreating: true)
            : new AiDecision(moveToPosition, targetModel.Model.Id, null, null, IsRetreating: true);
    }

    /// <summary>
    /// Pure edge-distance check for whether this enemy could charge the attacker from its current,
    /// unmoved position (the enemy's own SPD+3) - a simplification over full LOS/path-legal charge
    /// checking, used only to assess retreat threat, mirroring the existing CountThreats approximation.
    /// </summary>
    private static bool IsThreatenedByCharge(
        Vector2 attackerPos, float attackerRadiusMm, (ModelInstance Model, UnitDefinition Unit) enemy)
    {
        var enemyPos = new Vector2((float)enemy.Model.X, (float)enemy.Model.Y);
        var enemyRadiusMm = (float)Units.BaseRadiusMm(enemy.Unit.BaseSize);
        var edgeDistanceInches = Units.ToInches(Math.Max(0f, (enemyPos - attackerPos).Length() - attackerRadiusMm - enemyRadiusMm));
        return edgeDistanceInches <= enemy.Unit.Speed + 3;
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

            var killScore = ComputeKillScore(enemy, meleeOption);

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
        var ranked = RankDamageCapableTargets(livingEnemies, option);
        return ranked.Count > 0 ? ranked[0] : null;
    }

    /// <summary>
    /// All living enemies this option can ever damage (hard floor applied), best-by-killScore first - used
    /// where the AI needs to try progressively less-valuable targets if the best one turns out to be
    /// unengageable this activation (e.g. blocked line of sight).
    /// </summary>
    private static List<(ModelInstance Model, UnitDefinition Unit)> RankDamageCapableTargets(
        List<(ModelInstance Model, UnitDefinition Unit)> livingEnemies, AttackOption option)
    {
        return livingEnemies
            .Where(e => CanEverDamage(option.Pow, e.Unit.Armor))
            .OrderByDescending(e => ComputeKillScore(e, option))
            .ToList();
    }

    private static double ComputeKillScore((ModelInstance Model, UnitDefinition Unit) enemy, AttackOption option)
    {
        var effectiveHp = EffectiveRemainingHp(enemy.Model, enemy.Unit);
        var hitProb = HitProbability(option.ToHitStat, enemy.Unit.Defense);
        var expectedDamage = hitProb * Math.Max(0, 7 + option.Pow - enemy.Unit.Armor);
        return expectedDamage / effectiveHp;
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
