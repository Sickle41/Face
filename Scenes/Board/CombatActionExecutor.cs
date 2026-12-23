using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WarmachineClient.Api;
using WarmachineClient.Rules;
using Dto = WarmachineClient.Api.Dto;

namespace WarmachineClient.Scenes.Board;

public static class CombatActionExecutor
{
    public enum CombatActionKind
    {
        Melee,
        Ranged,
        Spell
    }

    public record AttackOutcome(
        bool Resolved,
        string? BlockedReason,
        AttackResult? Attack,
        string ResultSummary,
        bool RequiresColumnRoll,
        Dto.ModelInstance? PendingColumnModel,
        Dto.UnitDefinition? PendingColumnUnit,
        int PendingColumnDamage,
        bool PendingColumnKnockdown,
        bool TargetDestroyed);

    public record ColumnRollOutcome(
        bool NoOpenColumns,
        string ColumnName,
        int BoxesFilled,
        int TotalBoxes,
        bool AllDestroyed);

    public static async Task<AttackOutcome> ResolveAttackAsync(
        WarmachineApiClient client,
        Board board,
        Guid attackerId,
        Dto.ModelInstance attackerModel,
        Dto.UnitDefinition attackerUnit,
        Guid targetId,
        Dto.ModelInstance targetModel,
        Dto.UnitDefinition targetUnit,
        CombatActionKind kind,
        Dto.Spell? spell,
        string logPrefix = "",
        int toHitBonus = 0,
        bool chargeDamageBonus = false)
    {
        double rangeInches;
        Dto.CombatLogEventType eventType;
        string verb;

        switch (kind)
        {
            case CombatActionKind.Melee:
                rangeInches = attackerUnit.MeleeWeaponRange;
                eventType = Dto.CombatLogEventType.MeleeAttack;
                verb = "melee attacks";
                break;
            case CombatActionKind.Ranged:
                rangeInches = attackerUnit.RangedWeaponRange;
                eventType = Dto.CombatLogEventType.RangedAttack;
                verb = "shoots";
                break;
            case CombatActionKind.Spell:
                rangeInches = spell!.Range;
                eventType = Dto.CombatLogEventType.SpellCast;
                verb = $"casts {spell.Name} on";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }

        var distanceInches = RangeCheck.DistanceInInches(attackerModel, attackerUnit, targetModel, targetUnit);
        if (distanceInches > rangeInches + RangeCheck.ToleranceInches)
        {
            return new AttackOutcome(
                false,
                $"Out of range ({distanceInches:0.0}\" > {rangeInches}\"). Pick another target or Cancel.",
                null, string.Empty, false, null, null, 0, false, false);
        }

        var fromWorld = new Vector2((float)attackerModel.X, (float)attackerModel.Y);
        var toWorld = new Vector2((float)targetModel.X, (float)targetModel.Y);
        var attackerRadiusMm = (float)Units.BaseRadiusMm(attackerUnit.BaseSize);
        var modelBlockers = board.GetOtherModelDetails(attackerId)
            .Where(d => d.Model.Id != targetId)
            .Select(d => new LosBlocker(
                new Vector2((float)d.Model.X, (float)d.Model.Y),
                (float)Units.BaseRadiusMm(d.Unit.BaseSize),
                d.Unit.BaseSize));

        if (!LineOfSight.FindClearSightLine(fromWorld, attackerRadiusMm, toWorld, targetUnit.BaseSize, board.Terrain, modelBlockers).HasLineOfSight)
        {
            return new AttackOutcome(
                false,
                "No line of sight to target. Pick another target or Cancel.",
                null, string.Empty, false, null, null, 0, false, false);
        }

        var targetRadiusMm = (float)Units.BaseRadiusMm(targetUnit.BaseSize);
        var concealmentBonus = kind != CombatActionKind.Melee && TerrainEffects.IsFullyInsideForest(toWorld, targetRadiusMm, board.Terrain)
            ? 2
            : 0;

        var result = kind switch
        {
            CombatActionKind.Melee => AttackResolver.ResolveMeleeAttack(attackerUnit, targetUnit, chargeDamageBonus),
            CombatActionKind.Ranged => AttackResolver.ResolveRangedAttack(attackerUnit, targetUnit, toHitBonus, concealmentBonus),
            CombatActionKind.Spell => AttackResolver.ResolveSpellAttack(attackerUnit, spell!, targetUnit, concealmentBonus),
            _ => throw new InvalidOperationException()
        };

        var toHitStat = kind switch
        {
            CombatActionKind.Melee => attackerUnit.MeleeAttack,
            CombatActionKind.Ranged => attackerUnit.RangedAttack + toHitBonus,
            CombatActionKind.Spell => attackerUnit.ArcaneAttack,
            _ => 0
        };

        var pow = kind switch
        {
            CombatActionKind.Melee => attackerUnit.MeleeWeaponPow,
            CombatActionKind.Ranged => attackerUnit.RangedWeaponPow,
            CombatActionKind.Spell => spell!.Pow,
            _ => 0
        };

        var concealmentSuffix = concealmentBonus > 0 ? $"+{concealmentBonus} (concealment)" : "";
        var effectiveDefense = targetUnit.Defense + concealmentBonus;

        if (!result.Hit)
        {
            var missSummary =
                $"To-hit: {result.ToHitRoll.Die1}+{result.ToHitRoll.Die2}={result.ToHitRoll.Total} " +
                $"+ {toHitStat} vs DEF {effectiveDefense}{concealmentSuffix} -> Miss";

            await LogAttackAsync(client, board, attackerId, targetId, targetUnit, toHitStat, pow, result, verb, eventType, logPrefix, targetDefenseModifier: concealmentBonus);
            await MarkActivatedAsync(client, attackerId);
            await board.RefreshModels();

            return new AttackOutcome(true, null, result, missSummary, false, null, null, 0, false, false);
        }

        var bonusDieSuffix = result.BonusDamageDie > 0 ? $" +{result.BonusDamageDie} (charge bonus die)" : "";
        var hitSummary =
            $"To-hit: {result.ToHitRoll.Total} vs DEF {effectiveDefense}{concealmentSuffix} -> Hit. " +
            $"Damage: {result.DamageRoll!.Die1}+{result.DamageRoll.Die2}={result.DamageRoll.Total}{bonusDieSuffix} " +
            $"- ARM {targetUnit.Armor} = {result.DamageDealt}";

        if (targetUnit.DamageColumns.Count > 0)
        {
            await LogAttackAsync(client, board, attackerId, targetId, targetUnit, toHitStat, pow, result, verb, eventType, logPrefix, targetDefenseModifier: concealmentBonus);
            await MarkActivatedAsync(client, attackerId);
            await board.RefreshModels();

            return new AttackOutcome(
                true, null, result, hitSummary, true,
                targetModel, targetUnit, result.DamageDealt, result.InflictsKnockdown, false);
        }

        var newDamage = targetModel.DamageTaken + result.DamageDealt;
        var destroyed = newDamage >= targetUnit.DamageCapacity;
        var remainingWounds = Math.Max(0, targetUnit.DamageCapacity - newDamage);
        var woundsSuffix = $" {remainingWounds}/{targetUnit.DamageCapacity} wounds remaining.";

        await LogAttackAsync(client, board, attackerId, targetId, targetUnit, toHitStat, pow, result, verb, eventType, logPrefix, woundsSuffix, concealmentBonus);
        await MarkActivatedAsync(client, attackerId);
        await ApplyFlatDamageAsync(client, board, targetModel, newDamage, destroyed, result.InflictsKnockdown, logPrefix);

        return new AttackOutcome(true, null, result, hitSummary, false, null, null, 0, false, destroyed);
    }

    public static async Task<ColumnRollOutcome> RollDamageColumnAsync(
        WarmachineApiClient client,
        Board board,
        Dto.ModelInstance targetModel,
        Dto.UnitDefinition targetUnit,
        int damageAmount,
        bool inflictsKnockdown,
        string logPrefix = "")
    {
        var grid = targetModel.DamageGrid;
        var template = targetUnit.DamageColumns;

        var openIndexes = new List<int>();
        for (var i = 0; i < template.Count; i++)
        {
            var filled = i < grid.Count ? grid[i].BoxesFilled : 0;
            if (filled < template[i].TotalBoxes)
            {
                openIndexes.Add(i);
            }
        }

        if (openIndexes.Count == 0)
        {
            return new ColumnRollOutcome(true, string.Empty, 0, 0, true);
        }

        var chosenIndex = openIndexes[Random.Shared.Next(openIndexes.Count)];

        while (grid.Count < template.Count)
        {
            grid.Add(new Dto.DamageColumnState { Name = template[grid.Count].Name, BoxesFilled = 0 });
        }

        var touched = ApplyDamageWithRollover(grid, template, chosenIndex, damageAmount);
        var column = grid[chosenIndex];

        var allDestroyed = grid.Zip(template, (g, t) => g.BoxesFilled >= t.TotalBoxes).All(x => x);

        await client.PatchAsync($"/api/models/{targetModel.Id}/damage-grid", grid);

        if (allDestroyed || inflictsKnockdown)
        {
            var statusEffects = targetModel.StatusEffects.ToList();
            if (inflictsKnockdown && !statusEffects.Contains(Dto.StatusEffect.KnockedDown))
            {
                statusEffects.Add(Dto.StatusEffect.KnockedDown);
            }

            await client.PatchAsync($"/api/models/{targetModel.Id}/damage", new
            {
                damageTaken = targetModel.DamageTaken,
                isDestroyed = allDestroyed,
                statusEffects
            });
        }

        var description = BuildColumnDamageDescription(board.GetModelLabel(targetModel.Id), touched, template, grid, allDestroyed);
        await LogColumnHitAsync(client, board, targetModel.Id, description, allDestroyed, logPrefix);

        await board.RefreshModels();

        return new ColumnRollOutcome(false, template[chosenIndex].Name, column.BoxesFilled, template[chosenIndex].TotalBoxes, allDestroyed);
    }

    private static List<(int Index, int Applied)> ApplyDamageWithRollover(
        List<Dto.DamageColumnState> grid, List<Dto.DamageColumnTemplate> template, int startIndex, int damage)
    {
        var touched = new List<(int Index, int Applied)>();
        var remaining = damage;
        var index = startIndex;
        var columnsVisited = 0;

        while (remaining > 0 && columnsVisited < template.Count)
        {
            var column = grid[index];
            var capacity = template[index].TotalBoxes - column.BoxesFilled;

            if (capacity > 0)
            {
                var applied = Math.Min(capacity, remaining);
                column.BoxesFilled += applied;
                remaining -= applied;
                touched.Add((index, applied));
            }

            index = (index + 1) % template.Count;
            columnsVisited++;
        }

        return touched;
    }

    private static string BuildColumnDamageDescription(
        string modelLabel,
        List<(int Index, int Applied)> touched,
        List<Dto.DamageColumnTemplate> template,
        List<Dto.DamageColumnState> grid,
        bool allDestroyed)
    {
        var parts = new List<string>();
        for (var i = 0; i < touched.Count; i++)
        {
            var (index, applied) = touched[i];
            var columnName = template[index].Name;
            var boxesFilled = grid[index].BoxesFilled;
            var totalBoxes = template[index].TotalBoxes;

            var sentence = i == 0
                ? $"{modelLabel}'s {columnName} takes {applied} damage ({boxesFilled}/{totalBoxes})"
                : $"{applied} excess damage rolls over to {columnName} ({boxesFilled}/{totalBoxes})";

            if (boxesFilled >= totalBoxes)
            {
                sentence += " and is destroyed";
            }

            parts.Add(sentence);
        }

        var description = string.Join(". ", parts) + ".";

        if (allDestroyed)
        {
            description += $" {modelLabel} is destroyed.";
        }
        else
        {
            var totalRemaining = grid.Zip(template, (g, t) => Math.Max(0, t.TotalBoxes - g.BoxesFilled)).Sum();
            var totalCapacity = template.Sum(t => t.TotalBoxes);
            description += $" {totalRemaining}/{totalCapacity} boxes remaining.";
        }

        return description;
    }

    private static async Task ApplyFlatDamageAsync(
        WarmachineApiClient client,
        Board board,
        Dto.ModelInstance targetModel,
        int newDamage,
        bool destroyed,
        bool inflictsKnockdown,
        string logPrefix)
    {
        var statusEffects = targetModel.StatusEffects.ToList();
        if (inflictsKnockdown && !statusEffects.Contains(Dto.StatusEffect.KnockedDown))
        {
            statusEffects.Add(Dto.StatusEffect.KnockedDown);
        }

        await client.PatchAsync($"/api/models/{targetModel.Id}/damage", new
        {
            damageTaken = newDamage,
            isDestroyed = destroyed,
            statusEffects
        });

        if (destroyed)
        {
            await LogDestructionAsync(client, board, targetModel.Id, logPrefix);
        }

        await board.RefreshModels();
    }

    public static async Task MarkActivatedAsync(WarmachineApiClient client, Guid modelId)
    {
        try
        {
            await client.PatchAsync($"/api/models/{modelId}/activation", new { hasActivated = true });
        }
        catch (Exception)
        {
            // The attack result already applied; activation can still be marked via End Activation.
        }
    }

    private static async Task LogAttackAsync(
        WarmachineApiClient client,
        Board board,
        Guid attackerId,
        Guid targetId,
        Dto.UnitDefinition targetUnit,
        int toHitStat,
        int pow,
        AttackResult result,
        string verb,
        Dto.CombatLogEventType eventType,
        string logPrefix,
        string? hitSuffix = null,
        int targetDefenseModifier = 0)
    {
        if (board.Session is null)
        {
            return;
        }

        var effectiveDefense = targetUnit.Defense + targetDefenseModifier;
        var defenseText = targetDefenseModifier > 0 ? $"{effectiveDefense} (+{targetDefenseModifier} concealment)" : $"{effectiveDefense}";
        var toHitTotal = result.ToHitRoll.Total + toHitStat;
        var toHitText = $"rolled {result.ToHitRoll.Die1}+{result.ToHitRoll.Die2}={result.ToHitRoll.Total} " +
                         $"+{toHitStat} = {toHitTotal} vs DEF {defenseText}";

        string description;
        if (!result.Hit)
        {
            description = $"{logPrefix}{board.GetModelLabel(attackerId)} {verb} {board.GetModelLabel(targetId)} " +
                           $"({toHitText}) and misses.";
        }
        else
        {
            var bonusDieText = result.BonusDamageDie > 0 ? $" +{result.BonusDamageDie} (charge bonus die)" : "";
            var damageText = $"rolled {result.DamageRoll!.Die1}+{result.DamageRoll.Die2}={result.DamageRoll.Total}{bonusDieText} " +
                              $"+{pow} -ARM {targetUnit.Armor} = {result.DamageDealt}";
            description = $"{logPrefix}{board.GetModelLabel(attackerId)} {verb} {board.GetModelLabel(targetId)} " +
                           $"({toHitText}; {damageText}) for {result.DamageDealt} damage.{hitSuffix}";
        }

        try
        {
            await client.PostAsync<Dto.CombatLogEntry>($"/api/sessions/{board.Session.Id}/log", new
            {
                round = board.Session.CurrentRound,
                eventType,
                actorModelInstanceId = attackerId,
                targetModelInstanceId = targetId,
                description
            });
        }
        catch (Exception)
        {
            // A logging failure shouldn't hide the attack result that already rendered above.
        }
    }

    private static async Task LogColumnHitAsync(
        WarmachineApiClient client,
        Board board,
        Guid targetId,
        string description,
        bool destroyed,
        string logPrefix)
    {
        if (board.Session is null)
        {
            return;
        }

        description = $"{logPrefix}{description}";

        try
        {
            await client.PostAsync<Dto.CombatLogEntry>($"/api/sessions/{board.Session.Id}/log", new
            {
                round = board.Session.CurrentRound,
                eventType = destroyed ? Dto.CombatLogEventType.Destroyed : Dto.CombatLogEventType.Damage,
                actorModelInstanceId = (Guid?)null,
                targetModelInstanceId = targetId,
                description
            });
        }
        catch (Exception)
        {
            // A logging failure shouldn't hide the result already shown in the panel.
        }
    }

    private static async Task LogDestructionAsync(WarmachineApiClient client, Board board, Guid targetId, string logPrefix)
    {
        if (board.Session is null)
        {
            return;
        }

        try
        {
            await client.PostAsync<Dto.CombatLogEntry>($"/api/sessions/{board.Session.Id}/log", new
            {
                round = board.Session.CurrentRound,
                eventType = Dto.CombatLogEventType.Destroyed,
                actorModelInstanceId = (Guid?)null,
                targetModelInstanceId = targetId,
                description = $"{logPrefix}{board.GetModelLabel(targetId)} is destroyed."
            });
        }
        catch (Exception)
        {
            // A logging failure shouldn't hide the result already shown in the panel.
        }
    }
}
