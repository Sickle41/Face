using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WarmachineClient.Autoload;
using WarmachineClient.Rules;
using Dto = WarmachineClient.Api.Dto;

namespace WarmachineClient.Scenes.Board;

public partial class ActivationMenu : CanvasLayer
{
    private enum PendingActionType
    {
        Melee,
        Ranged,
        Spell
    }

    private Control _panelRoot = null!;
    private Label _headerLabel = null!;
    private Label _alreadyActivatedLabel = null!;

    private Control _movementSection = null!;
    private Button _forfeitButton = null!;
    private Button _aimButton = null!;
    private Button _advanceButton = null!;
    private Button _runButton = null!;
    private Button _chargeButton = null!;

    private Control _advanceRunSection = null!;
    private Label _advanceRunLabel = null!;
    private Button _advanceRunContinueButton = null!;
    private Button _advanceRunCancelButton = null!;

    private Control _actionsSection = null!;
    private Button _meleeButton = null!;
    private Button _rangedButton = null!;
    private Control _spellRow = null!;
    private OptionButton _spellOption = null!;
    private Button _castSpellButton = null!;
    private Button _endActivationButton = null!;

    private Control _chargeTargetSection = null!;
    private Label _chargeTargetLabel = null!;
    private Button _chargeTargetCancelButton = null!;

    private Control _awaitingTargetSection = null!;
    private Label _awaitingTargetLabel = null!;
    private Button _cancelButton = null!;

    private Control _confirmTargetSection = null!;
    private Label _confirmTargetLabel = null!;
    private Button _confirmAttackButton = null!;
    private Button _confirmCancelButton = null!;

    private Label _resultLabel = null!;
    private Button _rollColumnButton = null!;
    private Label _statusLabel = null!;

    private Board _board = null!;
    private ApiSettings _apiSettings = null!;
    private TargetingLineOverlay _targetingLine = null!;

    private List<Dto.Spell> _attackerSpells = new();

    private bool _awaitingTarget;
    private Guid _actingModelId;
    private PendingActionType _pendingActionType;
    private Dto.Spell? _pendingSpell;

    private Guid? _pendingConfirmTargetId;

    private Dto.ModelInstance? _pendingTargetModel;
    private Dto.UnitDefinition? _pendingTargetUnit;
    private int _pendingDamageAmount;
    private bool _pendingInflictsKnockdown;

    private bool _isDraggingPanel;
    private Vector2 _dragGrabOffset;

    private MovementActionType? _chosenMovementAction;
    private Guid? _movementChosenModelId;
    private Vector2 _activationStartPos;
    private double _activationStartFacing;
    private int _rangedToHitBonus;
    private bool _chargeMeleeOnly;
    private bool _awaitingChargeTarget;
    private bool _chargeDamageBonusPending;

    public override void _Ready()
    {
        _panelRoot = GetNode<Control>("Panel");
        _headerLabel = GetNode<Label>("Panel/VBoxContainer/HeaderLabel");
        _alreadyActivatedLabel = GetNode<Label>("Panel/VBoxContainer/AlreadyActivatedLabel");

        _movementSection = GetNode<Control>("Panel/VBoxContainer/MovementSection");
        _forfeitButton = GetNode<Button>("Panel/VBoxContainer/MovementSection/ForfeitButton");
        _aimButton = GetNode<Button>("Panel/VBoxContainer/MovementSection/AimButton");
        _advanceButton = GetNode<Button>("Panel/VBoxContainer/MovementSection/AdvanceButton");
        _runButton = GetNode<Button>("Panel/VBoxContainer/MovementSection/RunButton");
        _chargeButton = GetNode<Button>("Panel/VBoxContainer/MovementSection/ChargeButton");

        _advanceRunSection = GetNode<Control>("Panel/VBoxContainer/AdvanceRunSection");
        _advanceRunLabel = GetNode<Label>("Panel/VBoxContainer/AdvanceRunSection/AdvanceRunLabel");
        _advanceRunContinueButton = GetNode<Button>("Panel/VBoxContainer/AdvanceRunSection/AdvanceRunContinueButton");
        _advanceRunCancelButton = GetNode<Button>("Panel/VBoxContainer/AdvanceRunSection/AdvanceRunCancelButton");

        _actionsSection = GetNode<Control>("Panel/VBoxContainer/ActionsSection");
        _meleeButton = GetNode<Button>("Panel/VBoxContainer/ActionsSection/MeleeButton");
        _rangedButton = GetNode<Button>("Panel/VBoxContainer/ActionsSection/RangedButton");
        _spellRow = GetNode<Control>("Panel/VBoxContainer/ActionsSection/SpellRow");
        _spellOption = GetNode<OptionButton>("Panel/VBoxContainer/ActionsSection/SpellRow/SpellOption");
        _castSpellButton = GetNode<Button>("Panel/VBoxContainer/ActionsSection/CastSpellButton");
        _endActivationButton = GetNode<Button>("Panel/VBoxContainer/ActionsSection/EndActivationButton");

        _chargeTargetSection = GetNode<Control>("Panel/VBoxContainer/ChargeTargetSection");
        _chargeTargetLabel = GetNode<Label>("Panel/VBoxContainer/ChargeTargetSection/ChargeTargetLabel");
        _chargeTargetCancelButton = GetNode<Button>("Panel/VBoxContainer/ChargeTargetSection/ChargeTargetCancelButton");

        _awaitingTargetSection = GetNode<Control>("Panel/VBoxContainer/AwaitingTargetSection");
        _awaitingTargetLabel = GetNode<Label>("Panel/VBoxContainer/AwaitingTargetSection/AwaitingTargetLabel");
        _cancelButton = GetNode<Button>("Panel/VBoxContainer/AwaitingTargetSection/CancelButton");

        _confirmTargetSection = GetNode<Control>("Panel/VBoxContainer/ConfirmTargetSection");
        _confirmTargetLabel = GetNode<Label>("Panel/VBoxContainer/ConfirmTargetSection/ConfirmTargetLabel");
        _confirmAttackButton = GetNode<Button>("Panel/VBoxContainer/ConfirmTargetSection/ConfirmButtonRow/ConfirmAttackButton");
        _confirmCancelButton = GetNode<Button>("Panel/VBoxContainer/ConfirmTargetSection/ConfirmButtonRow/ConfirmCancelButton");

        _resultLabel = GetNode<Label>("Panel/VBoxContainer/ResultLabel");
        _rollColumnButton = GetNode<Button>("Panel/VBoxContainer/RollColumnButton");
        _statusLabel = GetNode<Label>("Panel/VBoxContainer/StatusLabel");

        _apiSettings = GetNode<ApiSettings>("/root/ApiSettings");
        _board = GetParent<Board>();
        _targetingLine = _board.GetNode<TargetingLineOverlay>("TargetingLine");

        _forfeitButton.Pressed += () =>
        {
            _chosenMovementAction = MovementActionType.Forfeit;
            RenderForSelection();
        };
        _aimButton.Pressed += () =>
        {
            _chosenMovementAction = MovementActionType.Aim;
            _rangedToHitBonus = 2;
            RenderForSelection();
        };
        _advanceButton.Pressed += BeginAdvance;
        _runButton.Pressed += BeginRun;
        _chargeButton.Pressed += BeginCharge;
        _advanceRunContinueButton.Pressed += () => _ = AdvanceRunContinue();
        _advanceRunCancelButton.Pressed += () => _ = AbandonInProgressMovement();
        _chargeTargetCancelButton.Pressed += CancelChargeTargeting;

        _meleeButton.Pressed += () => BeginTargeting(PendingActionType.Melee);
        _rangedButton.Pressed += () => BeginTargeting(PendingActionType.Ranged);
        _castSpellButton.Pressed += () => BeginTargeting(PendingActionType.Spell);
        _endActivationButton.Pressed += () => _ = EndActivation();
        _cancelButton.Pressed += CancelTargeting;
        _confirmAttackButton.Pressed += () => _ = ConfirmAttack();
        _confirmCancelButton.Pressed += CancelConfirmation;
        _rollColumnButton.Pressed += () => _ = RollDamageColumn();

        _board.Connect(Board.SignalName.SelectionChanged, Callable.From(OnSelectionChanged));
        _board.Connect(Board.SignalName.BoardStateChanged, Callable.From(OnSelectionChanged));

        _panelRoot.GuiInput += OnPanelGuiInput;

        RenderForSelection();
    }

    private void OnPanelGuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton mouseButton && mouseButton.ButtonIndex == MouseButton.Left)
        {
            _isDraggingPanel = mouseButton.Pressed;
            if (_isDraggingPanel)
            {
                _dragGrabOffset = _panelRoot.GetGlobalMousePosition() - _panelRoot.Position;
            }
        }
        else if (@event is InputEventMouseMotion && _isDraggingPanel)
        {
            var viewportSize = GetViewport().GetVisibleRect().Size;
            var maxPosition = viewportSize - _panelRoot.Size;
            var newPosition = _panelRoot.GetGlobalMousePosition() - _dragGrabOffset;
            _panelRoot.Position = new Vector2(
                Mathf.Clamp(newPosition.X, 0, Mathf.Max(0, maxPosition.X)),
                Mathf.Clamp(newPosition.Y, 0, Mathf.Max(0, maxPosition.Y)));
        }
    }

    private void OnSelectionChanged()
    {
        if (_awaitingChargeTarget)
        {
            var chargeTargetId = _board.SelectedModelInstanceId;
            if (chargeTargetId.HasValue)
            {
                _ = TryExecuteCharge(chargeTargetId.Value);
            }

            return;
        }

        if (_awaitingTarget)
        {
            var targetId = _board.SelectedModelInstanceId;
            if (targetId.HasValue)
            {
                BeginTargetConfirmation(targetId.Value);
            }

            return;
        }

        RenderForSelection();
    }

    private void RenderForSelection()
    {
        if (_board.Session?.Status == Dto.SessionStatus.Setup)
        {
            _movementSection.Visible = false;
            _advanceRunSection.Visible = false;
            _chargeTargetSection.Visible = false;
            _actionsSection.Visible = false;
            _awaitingTargetSection.Visible = false;
            _confirmTargetSection.Visible = false;
            _alreadyActivatedLabel.Visible = false;
            _rollColumnButton.Visible = false;
            _resultLabel.Text = string.Empty;

            _panelRoot.Visible = _board.SelectedModelInstanceId.HasValue;
            if (_panelRoot.Visible)
            {
                _statusLabel.Text = "Deployment phase - drag your models into their zone, then press Begin Game.";
            }

            return;
        }

        if (_pendingConfirmTargetId.HasValue)
        {
            return;
        }

        if (_pendingTargetModel is not null && _board.GetModelDetails(_pendingTargetModel.Id) is null)
        {
            _pendingTargetModel = null;
            _pendingTargetUnit = null;
            _pendingInflictsKnockdown = false;
        }

        if (_pendingTargetModel is not null)
        {
            _panelRoot.Visible = true;
            _movementSection.Visible = false;
            _advanceRunSection.Visible = false;
            _chargeTargetSection.Visible = false;
            _actionsSection.Visible = false;
            _awaitingTargetSection.Visible = false;
            _confirmTargetSection.Visible = false;
            _alreadyActivatedLabel.Visible = false;
            _rollColumnButton.Visible = true;
            return;
        }

        _rollColumnButton.Visible = false;
        _resultLabel.Text = string.Empty;
        _statusLabel.Text = string.Empty;
        _awaitingTargetSection.Visible = false;
        _confirmTargetSection.Visible = false;

        var selectedId = _board.SelectedModelInstanceId;
        if (!selectedId.HasValue)
        {
            _panelRoot.Visible = false;
            return;
        }

        var details = _board.GetModelDetails(selectedId.Value);
        if (details is null)
        {
            _panelRoot.Visible = false;
            return;
        }

        var (model, unit, armyName) = details.Value;
        _panelRoot.Visible = true;
        _headerLabel.Text = $"{armyName}: {unit.Name} {_board.GetModelDesignation(selectedId.Value)}";

        if (model.HasActivated)
        {
            ResetMovementChoice();
            _movementSection.Visible = false;
            _advanceRunSection.Visible = false;
            _chargeTargetSection.Visible = false;
            _actionsSection.Visible = false;
            _alreadyActivatedLabel.Visible = true;
            return;
        }

        _alreadyActivatedLabel.Visible = false;

        if (_movementChosenModelId != selectedId.Value)
        {
            if (_chosenMovementAction is MovementActionType.Advance or MovementActionType.Run)
            {
                _ = AbandonInProgressMovement();
                return;
            }

            ResetMovementChoice();
        }

        if (_chosenMovementAction is null)
        {
            _movementChosenModelId = selectedId.Value;
            _activationStartPos = new Vector2((float)model.X, (float)model.Y);
            _activationStartFacing = model.Facing;
            _movementSection.Visible = true;
            _advanceRunSection.Visible = false;
            _chargeTargetSection.Visible = false;
            _actionsSection.Visible = false;
            return;
        }

        _movementSection.Visible = false;
        _advanceRunSection.Visible = false;
        _chargeTargetSection.Visible = false;
        _actionsSection.Visible = true;
        _rangedButton.Visible = unit.RangedWeaponRof > 0 && !_chargeMeleeOnly;
        _rangedButton.Disabled = _chargeMeleeOnly;

        _ = LoadSpellsFor(unit);
    }

    private void ResetMovementChoice()
    {
        _chosenMovementAction = null;
        _movementChosenModelId = null;
        _rangedToHitBonus = 0;
        _chargeMeleeOnly = false;
        _chargeDamageBonusPending = false;
        _awaitingChargeTarget = false;
        _board.ClearMovementAllowance();
    }

    private void BeginAdvance()
    {
        var selectedId = _board.SelectedModelInstanceId;
        if (!selectedId.HasValue)
        {
            return;
        }

        var details = _board.GetModelDetails(selectedId.Value);
        if (details is null)
        {
            return;
        }

        var (_, unit, _) = details.Value;
        _chosenMovementAction = MovementActionType.Advance;
        _board.SetMovementAllowance(selectedId.Value, (float)Units.ToMm(unit.Speed));
        ShowAdvanceRunSection("Drag the model up to its SPD, then press Continue.");
    }

    private void BeginRun()
    {
        var selectedId = _board.SelectedModelInstanceId;
        if (!selectedId.HasValue)
        {
            return;
        }

        var details = _board.GetModelDetails(selectedId.Value);
        if (details is null)
        {
            return;
        }

        var (_, unit, _) = details.Value;
        _chosenMovementAction = MovementActionType.Run;
        _board.SetMovementAllowance(selectedId.Value, (float)Units.ToMm(unit.Speed + 5));
        ShowAdvanceRunSection("Drag the model up to SPD+5, then press Continue. This forfeits the combat action.");
    }

    private void ShowAdvanceRunSection(string label)
    {
        _movementSection.Visible = false;
        _advanceRunSection.Visible = true;
        _advanceRunLabel.Text = label;
    }

    private async Task AdvanceRunContinue()
    {
        _board.ClearMovementAllowance();
        _advanceRunSection.Visible = false;

        if (_chosenMovementAction == MovementActionType.Run)
        {
            await EndActivation();
            return;
        }

        RenderForSelection();
    }

    private async Task AbandonInProgressMovement()
    {
        _board.ClearMovementAllowance();
        _advanceRunSection.Visible = false;

        if (_movementChosenModelId is Guid id)
        {
            var current = _board.GetModelDetails(id);
            if (current is not null &&
                (current.Value.Model.X != _activationStartPos.X || current.Value.Model.Y != _activationStartPos.Y))
            {
                await _board.MoveModelAsync(id, _activationStartPos.X, _activationStartPos.Y, _activationStartFacing);
                _board.SelectModel(id);
            }
        }

        ResetMovementChoice();
        RenderForSelection();
    }

    private void BeginCharge()
    {
        var selectedId = _board.SelectedModelInstanceId;
        if (!selectedId.HasValue)
        {
            return;
        }

        _actingModelId = selectedId.Value;
        _chosenMovementAction = MovementActionType.Charge;
        _awaitingChargeTarget = true;
        _movementSection.Visible = false;
        _chargeTargetSection.Visible = true;
        _chargeTargetLabel.Text = "Click an enemy model to charge.";
        _statusLabel.Text = string.Empty;
    }

    private void CancelChargeTargeting()
    {
        _chargeTargetSection.Visible = false;
        ResetMovementChoice();
        RenderForSelection();
    }

    private async Task TryExecuteCharge(Guid targetId)
    {
        if (targetId == _actingModelId ||
            _board.GetParticipantForModel(targetId)?.Id == _board.GetParticipantForModel(_actingModelId)?.Id)
        {
            _statusLabel.Text = "Charge requires an enemy model. Pick another target or Cancel.";
            return;
        }

        var attackerDetails = _board.GetModelDetails(_actingModelId);
        var targetDetails = _board.GetModelDetails(targetId);
        if (attackerDetails is null || targetDetails is null)
        {
            _statusLabel.Text = "Could not resolve attacker/target.";
            return;
        }

        var (attackerModel, attackerUnit, _) = attackerDetails.Value;
        var (targetModel, targetUnit, _) = targetDetails.Value;

        var attackerPos = new Vector2((float)attackerModel.X, (float)attackerModel.Y);
        var targetPos = new Vector2((float)targetModel.X, (float)targetModel.Y);
        var attackerRadiusMm = (float)Units.BaseRadiusMm(attackerUnit.BaseSize);
        var targetRadiusMm = (float)Units.BaseRadiusMm(targetUnit.BaseSize);

        var otherModels = _board.GetOtherModelDetails(_actingModelId).Where(d => d.Model.Id != targetId).ToList();
        var modelBlockers = otherModels.Select(d => new LosBlocker(
            new Vector2((float)d.Model.X, (float)d.Model.Y),
            (float)Units.BaseRadiusMm(d.Unit.BaseSize),
            d.Unit.BaseSize));
        var obstructions = otherModels.Select(d => new MovementValidator.Obstruction(
            new Vector2((float)d.Model.X, (float)d.Model.Y),
            (float)Units.BaseRadiusMm(d.Unit.BaseSize),
            d.Model.Id));

        var result = ChargeMath.Evaluate(
            attackerPos, attackerRadiusMm, attackerUnit.MeleeWeaponRange, attackerUnit.Speed + 3,
            targetPos, targetRadiusMm, targetUnit.BaseSize,
            _board.Terrain, modelBlockers, obstructions);

        if (!result.Legal)
        {
            _statusLabel.Text = $"{result.RejectionReason} Pick another target or Cancel.";
            return;
        }

        _awaitingChargeTarget = false;
        _chargeTargetSection.Visible = false;

        await _board.MoveModelAsync(_actingModelId, result.Destination.X, result.Destination.Y, attackerModel.Facing);

        _chargeDamageBonusPending = result.BonusEligible;
        _chargeMeleeOnly = true;
        _board.SelectModel(_actingModelId);
    }

    private async Task LoadSpellsFor(Dto.UnitDefinition unit)
    {
        try
        {
            _attackerSpells = await _apiSettings.Client.GetAsync<List<Dto.Spell>>($"/api/units/{unit.Id}/spells");
        }
        catch (Exception)
        {
            _attackerSpells = new List<Dto.Spell>();
        }

        var hasSpells = _attackerSpells.Count > 0 && !_chargeMeleeOnly;
        _spellRow.Visible = hasSpells;
        _castSpellButton.Visible = hasSpells;
        _castSpellButton.Disabled = _chargeMeleeOnly;

        _spellOption.Clear();
        foreach (var spell in _attackerSpells)
        {
            _spellOption.AddItem($"{spell.Name} (RNG {spell.Range}, POW {spell.Pow})");
        }

        _spellOption.Selected = hasSpells ? 0 : -1;
    }

    private void BeginTargeting(PendingActionType actionType)
    {
        var selectedId = _board.SelectedModelInstanceId;
        if (!selectedId.HasValue)
        {
            return;
        }

        if (actionType == PendingActionType.Spell &&
            (_spellOption.Selected < 0 || _spellOption.Selected >= _attackerSpells.Count))
        {
            _statusLabel.Text = "Select a spell.";
            return;
        }

        _actingModelId = selectedId.Value;
        _pendingActionType = actionType;
        _pendingSpell = actionType == PendingActionType.Spell ? _attackerSpells[_spellOption.Selected] : null;
        _awaitingTarget = true;
        _pendingConfirmTargetId = null;
        _confirmTargetSection.Visible = false;
        _targetingLine.Clear();

        _actionsSection.Visible = false;
        _awaitingTargetSection.Visible = true;
        _awaitingTargetLabel.Text = $"Click a target on the board for this {actionType} attack.";
        _statusLabel.Text = string.Empty;
    }

    private void BeginTargetConfirmation(Guid targetId)
    {
        if (targetId == _actingModelId)
        {
            _statusLabel.Text = "Pick a different model as the target.";
            return;
        }

        var attackerDetails = _board.GetModelDetails(_actingModelId);
        var targetDetails = _board.GetModelDetails(targetId);
        if (attackerDetails is null || targetDetails is null)
        {
            _statusLabel.Text = "Could not resolve attacker/target.";
            return;
        }

        var (attackerModel, attackerUnit, _) = attackerDetails.Value;
        var (targetModel, targetUnit, _) = targetDetails.Value;

        var rangeInches = _pendingActionType switch
        {
            PendingActionType.Melee => (double)attackerUnit.MeleeWeaponRange,
            PendingActionType.Ranged => attackerUnit.RangedWeaponRange,
            PendingActionType.Spell => _pendingSpell!.Range,
            _ => 0
        };

        var distanceInches = RangeCheck.DistanceInInches(attackerModel, attackerUnit, targetModel, targetUnit);
        if (distanceInches > rangeInches + RangeCheck.ToleranceInches)
        {
            _statusLabel.Text = $"Out of range ({distanceInches:0.0}\" > {rangeInches}\"). Pick another target or Cancel.";
            return;
        }

        var attackerCenter = new Vector2((float)attackerModel.X, (float)attackerModel.Y);
        var targetCenter = new Vector2((float)targetModel.X, (float)targetModel.Y);
        var attackerRadiusMm = (float)Units.BaseRadiusMm(attackerUnit.BaseSize);
        var modelBlockers = _board.GetOtherModelDetails(_actingModelId)
            .Where(d => d.Model.Id != targetId)
            .Select(d => new LosBlocker(
                new Vector2((float)d.Model.X, (float)d.Model.Y),
                (float)Units.BaseRadiusMm(d.Unit.BaseSize),
                d.Unit.BaseSize));
        var losResult = LineOfSight.FindClearSightLine(attackerCenter, attackerRadiusMm, targetCenter, targetUnit.BaseSize, _board.Terrain, modelBlockers);

        if (!losResult.HasLineOfSight)
        {
            _statusLabel.Text = "No line of sight to target. Pick another target or Cancel.";
            return;
        }

        _pendingConfirmTargetId = targetId;
        _awaitingTarget = false;
        _awaitingTargetSection.Visible = false;
        _confirmTargetSection.Visible = true;
        _confirmTargetLabel.Text = $"Attack {_board.GetModelLabel(targetId)}?";
        _statusLabel.Text = string.Empty;

        _targetingLine.ShowLine(losResult.FromPoint!.Value, losResult.ToPoint!.Value);
    }

    private async Task ConfirmAttack()
    {
        if (_pendingConfirmTargetId is not Guid targetId)
        {
            return;
        }

        _pendingConfirmTargetId = null;
        _confirmTargetSection.Visible = false;
        _targetingLine.Clear();

        _confirmAttackButton.Disabled = true;
        try
        {
            await ResolveTargetSelection(targetId);
        }
        finally
        {
            _confirmAttackButton.Disabled = false;
        }
    }

    private void CancelConfirmation()
    {
        _pendingConfirmTargetId = null;
        _confirmTargetSection.Visible = false;
        _targetingLine.Clear();
        _awaitingTarget = true;
        _awaitingTargetSection.Visible = true;
    }

    private void CancelTargeting()
    {
        _awaitingTarget = false;
        _pendingConfirmTargetId = null;
        _confirmTargetSection.Visible = false;
        _targetingLine.Clear();
        _awaitingTargetSection.Visible = false;
        RenderForSelection();
    }

    private async Task ResolveTargetSelection(Guid targetId)
    {
        if (targetId == _actingModelId)
        {
            _statusLabel.Text = "Pick a different model as the target.";
            return;
        }

        var attackerDetails = _board.GetModelDetails(_actingModelId);
        var targetDetails = _board.GetModelDetails(targetId);
        if (attackerDetails is null || targetDetails is null)
        {
            _statusLabel.Text = "Could not resolve attacker/target.";
            return;
        }

        var (attackerModel, attackerUnit, _) = attackerDetails.Value;
        var (targetModel, targetUnit, _) = targetDetails.Value;

        var kind = _pendingActionType switch
        {
            PendingActionType.Melee => CombatActionExecutor.CombatActionKind.Melee,
            PendingActionType.Ranged => CombatActionExecutor.CombatActionKind.Ranged,
            PendingActionType.Spell => CombatActionExecutor.CombatActionKind.Spell,
            _ => throw new InvalidOperationException()
        };

        var attackerId = _actingModelId;

        var outcome = await CombatActionExecutor.ResolveAttackAsync(
            _apiSettings.Client, _board, attackerId, attackerModel, attackerUnit,
            targetId, targetModel, targetUnit, kind, _pendingSpell,
            toHitBonus: kind == CombatActionExecutor.CombatActionKind.Ranged ? _rangedToHitBonus : 0,
            chargeDamageBonus: kind == CombatActionExecutor.CombatActionKind.Melee && _chargeDamageBonusPending);

        if (kind == CombatActionExecutor.CombatActionKind.Ranged)
        {
            _rangedToHitBonus = 0;
        }

        if (!outcome.Resolved)
        {
            RenderForSelection();
            _statusLabel.Text = outcome.BlockedReason;
            return;
        }

        ResetMovementChoice();
        _awaitingTarget = false;
        _awaitingTargetSection.Visible = false;
        _resultLabel.Text = outcome.ResultSummary;

        if (outcome.RequiresColumnRoll)
        {
            _pendingTargetModel = outcome.PendingColumnModel;
            _pendingTargetUnit = outcome.PendingColumnUnit;
            _pendingDamageAmount = outcome.PendingColumnDamage;
            _pendingInflictsKnockdown = outcome.PendingColumnKnockdown;
            _statusLabel.Text = "Hit a warjack/warbeast - roll for damage column.";
        }
        else if (outcome.TargetDestroyed)
        {
            _statusLabel.Text = "Target destroyed.";
        }

        RenderForSelection();
    }

    private async Task EndActivation()
    {
        var selectedId = _board.SelectedModelInstanceId;
        if (!selectedId.HasValue)
        {
            return;
        }

        try
        {
            await CombatActionExecutor.MarkActivatedAsync(_apiSettings.Client, selectedId.Value);
            ResetMovementChoice();
            await _board.RefreshModels();
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Failed: {ex.Message}";
        }
    }

    private async Task RollDamageColumn()
    {
        if (_pendingTargetModel is null || _pendingTargetUnit is null)
        {
            return;
        }

        _rollColumnButton.Disabled = true;
        try
        {
            var outcome = await CombatActionExecutor.RollDamageColumnAsync(
                _apiSettings.Client, _board, _pendingTargetModel, _pendingTargetUnit,
                _pendingDamageAmount, _pendingInflictsKnockdown);

            if (outcome.NoOpenColumns)
            {
                _pendingTargetModel = null;
                _pendingTargetUnit = null;
                _pendingInflictsKnockdown = false;
                RenderForSelection();
                _statusLabel.Text = "All systems already destroyed.";
                return;
            }

            _pendingTargetModel = null;
            _pendingTargetUnit = null;
            _pendingInflictsKnockdown = false;
            RenderForSelection();
            _statusLabel.Text = $"Rolled column: {outcome.ColumnName} " +
                                 $"({outcome.BoxesFilled}/{outcome.TotalBoxes})" +
                                 (outcome.AllDestroyed ? " - DESTROYED" : string.Empty);
        }
        finally
        {
            _rollColumnButton.Disabled = false;
        }
    }
}
