using System;
using WarmachineClient.Api.Dto;

namespace WarmachineClient.Rules;

public record AttackResult(DiceRollResult ToHitRoll, bool Hit, DiceRollResult? DamageRoll, int DamageDealt, int BonusDamageDie = 0)
{
    /// <summary>
    /// A doubles damage roll knocks the target down - a simplified stand-in for the real rulebook's
    /// per-weapon critical-effect text, which isn't modeled as structured data yet.
    /// </summary>
    public bool InflictsKnockdown => Hit && (DamageRoll?.IsDoubles ?? false);
}

public static class AttackResolver
{
    public static AttackResult ResolveMeleeAttack(UnitDefinition attackerUnit, UnitDefinition targetUnit, bool chargeDamageBonus = false)
    {
        return Resolve(attackerUnit.MeleeAttack, attackerUnit.MeleeWeaponPow, targetUnit, chargeDamageBonus);
    }

    public static AttackResult ResolveRangedAttack(UnitDefinition attackerUnit, UnitDefinition targetUnit, int toHitBonus = 0, int targetDefenseModifier = 0)
    {
        return Resolve(attackerUnit.RangedAttack + toHitBonus, attackerUnit.RangedWeaponPow, targetUnit, targetDefenseModifier: targetDefenseModifier);
    }

    public static AttackResult ResolveSpellAttack(UnitDefinition attackerUnit, Spell spell, UnitDefinition targetUnit, int targetDefenseModifier = 0)
    {
        return Resolve(attackerUnit.ArcaneAttack, spell.Pow, targetUnit, targetDefenseModifier: targetDefenseModifier);
    }

    private static AttackResult Resolve(int toHitStat, int pow, UnitDefinition targetUnit, bool chargeDamageBonus = false, int targetDefenseModifier = 0)
    {
        var toHitRoll = DiceRoller.Roll2d6();
        var hit = toHitRoll.Total + toHitStat >= targetUnit.Defense + targetDefenseModifier;

        if (!hit)
        {
            return new AttackResult(toHitRoll, false, null, 0);
        }

        var damageRoll = DiceRoller.Roll2d6();
        var damageDealt = Math.Max(0, damageRoll.Total + pow - targetUnit.Armor);

        if (chargeDamageBonus)
        {
            var bonusDie = DiceRoller.RollBonusDie();
            damageDealt += bonusDie;
            return new AttackResult(toHitRoll, true, damageRoll, damageDealt, bonusDie);
        }

        return new AttackResult(toHitRoll, true, damageRoll, damageDealt);
    }
}
