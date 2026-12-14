using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WarmachineClient.Api;
using WarmachineClient.Rules;
using Dto = WarmachineClient.Api.Dto;

namespace WarmachineClient.Scenes.Board;

/// <summary>
/// Resolves one AI-controlled participant's model-activation at a time, driven by a human pressing
/// "Next AI Action". Decision-making lives in <see cref="AiTacticalPlanner"/>; execution reuses the same
/// <see cref="CombatActionExecutor"/> the human-driven <see cref="ActivationMenu"/> calls. Every press
/// resolves one model's full activation (an optional move plus an optional combat action together),
/// never just half of it.
/// </summary>
public class AiTurnController
{
    private const string LogPrefix = "[AI] ";

    private readonly Board _board;
    private readonly WarmachineApiClient _client;

    public AiTurnController(Board board, WarmachineApiClient client)
    {
        _board = board;
        _client = client;
    }

    public async Task<string> RunNextActionAsync(Guid activeParticipantId)
    {
        var participant = _board.Participants.FirstOrDefault(p => p.Id == activeParticipantId);
        if (participant is null)
        {
            return "No active participant.";
        }

        var armyName = _board.GetArmyName(participant.ArmyId);

        var pending = _board.GetModelsForParticipant(activeParticipantId)
            .Where(m => !m.HasActivated)
            .OrderBy(m => _board.GetModelDesignation(m.Id), StringComparer.Ordinal)
            .ToList();

        if (pending.Count == 0)
        {
            return $"All of {armyName}'s models have activated this round.";
        }

        var details = _board.GetModelDetails(pending[0].Id);
        if (details is null)
        {
            return "Could not resolve the next model.";
        }

        var (model, unit, _) = details.Value;
        var attackerLabel = _board.GetModelLabel(model.Id);

        List<Dto.Spell> spells;
        try
        {
            spells = await _client.GetAsync<List<Dto.Spell>>($"/api/units/{unit.Id}/spells");
        }
        catch (Exception)
        {
            spells = new List<Dto.Spell>();
        }

        var enemies = new List<(Dto.ModelInstance Model, Dto.UnitDefinition Unit)>();
        foreach (var enemyModel in _board.GetEnemyModelsFor(activeParticipantId))
        {
            var enemyDetails = _board.GetModelDetails(enemyModel.Id);
            if (enemyDetails is not null)
            {
                enemies.Add((enemyDetails.Value.Model, enemyDetails.Value.Unit));
            }
        }

        var allOtherModels = new List<(Dto.ModelInstance Model, Dto.UnitDefinition Unit)>();
        foreach (var (otherModel, otherUnit) in _board.GetOtherModelDetails(model.Id))
        {
            allOtherModels.Add((otherModel, otherUnit));
        }

        var decision = AiTacticalPlanner.Decide(model, unit, spells, enemies, allOtherModels, _board.Terrain);

        if (decision.TargetModelId is null)
        {
            await CombatActionExecutor.MarkActivatedAsync(_client, model.Id);
            await LogAsync(model.Id, Dto.CombatLogEventType.Custom, $"{attackerLabel} has no valid target and holds position.");
            await _board.RefreshModels();
            return $"{attackerLabel} holds position (no valid target).";
        }

        var targetLabel = _board.GetModelLabel(decision.TargetModelId.Value);

        if (decision.MoveToPosition is Vector2 destination)
        {
            await _board.MoveModelAsync(model.Id, destination.X, destination.Y, model.Facing);
            var moveDescription = decision.IsRetreating
                ? $"{attackerLabel} retreats from danger."
                : decision.IsCharge
                    ? $"{attackerLabel} charges {targetLabel}."
                    : decision.IsRun
                        ? $"{attackerLabel} runs toward {targetLabel}."
                        : $"{attackerLabel} moves toward {targetLabel}.";
            await LogAsync(model.Id, Dto.CombatLogEventType.Movement, moveDescription);

            var movedDetails = _board.GetModelDetails(model.Id);
            if (movedDetails is not null)
            {
                model = movedDetails.Value.Model;
            }
        }

        if (decision.AttackKind is null)
        {
            await CombatActionExecutor.MarkActivatedAsync(_client, model.Id);
            await _board.RefreshModels();
            return decision.IsRetreating
                ? $"{attackerLabel} retreats from danger but can't find a shot."
                : decision.IsRun
                    ? $"{attackerLabel} runs toward {targetLabel}, forfeiting its combat action."
                    : $"{attackerLabel} moves toward {targetLabel} but can't yet reach them this activation.";
        }

        var targetDetails = _board.GetModelDetails(decision.TargetModelId.Value);
        if (targetDetails is null)
        {
            await CombatActionExecutor.MarkActivatedAsync(_client, model.Id);
            await _board.RefreshModels();
            return $"{attackerLabel}'s target is no longer available; holds position.";
        }

        var (targetModel, targetUnit, _) = targetDetails.Value;

        var outcome = await CombatActionExecutor.ResolveAttackAsync(
            _client, _board, model.Id, model, unit,
            targetModel.Id, targetModel, targetUnit,
            decision.AttackKind.Value, decision.Spell, LogPrefix,
            toHitBonus: decision.IsAim ? 2 : 0,
            chargeDamageBonus: decision.ChargeGrantsBonus);

        var attackVerb = decision.IsAim
            ? "aims and attacks"
            : decision.IsRetreating
                ? "retreats and attacks"
                : "attacks";

        if (!outcome.Resolved)
        {
            await CombatActionExecutor.MarkActivatedAsync(_client, model.Id);
            await _board.RefreshModels();
            return $"{attackerLabel} could not complete its attack on {targetLabel} ({outcome.BlockedReason}) and holds position.";
        }

        if (outcome.RequiresColumnRoll)
        {
            var columnOutcome = await CombatActionExecutor.RollDamageColumnAsync(
                _client, _board, outcome.PendingColumnModel!, outcome.PendingColumnUnit!,
                outcome.PendingColumnDamage, outcome.PendingColumnKnockdown, LogPrefix);

            return columnOutcome.NoOpenColumns
                ? $"{attackerLabel} {attackVerb} {targetLabel} - already destroyed."
                : $"{attackerLabel} {attackVerb} {targetLabel}: {columnOutcome.ColumnName} " +
                  $"({columnOutcome.BoxesFilled}/{columnOutcome.TotalBoxes})" +
                  (columnOutcome.AllDestroyed ? " - DESTROYED." : ".");
        }

        return outcome.TargetDestroyed
            ? $"{attackerLabel} {attackVerb} {targetLabel} - destroyed!"
            : $"{attackerLabel} {attackVerb} {targetLabel}: {outcome.ResultSummary}";
    }

    private async Task LogAsync(Guid actorId, Dto.CombatLogEventType eventType, string description)
    {
        if (_board.Session is null)
        {
            return;
        }

        try
        {
            await _client.PostAsync<Dto.CombatLogEntry>($"/api/sessions/{_board.Session.Id}/log", new
            {
                round = _board.Session.CurrentRound,
                eventType,
                actorModelInstanceId = actorId,
                targetModelInstanceId = (Guid?)null,
                description = $"{LogPrefix}{description}"
            });
        }
        catch (Exception)
        {
            // A logging failure shouldn't block the AI's turn from continuing.
        }
    }
}
