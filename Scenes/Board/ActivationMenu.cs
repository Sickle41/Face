using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using WarmachineClient.Autoload;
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

    private Control _actionsSection = null!;
    private Button _meleeButton = null!;
    private Button _rangedButton = null!;
    private Control _spellRow = null!;
    private OptionButton _spellOption = null!;
    private Button _castSpellButton = null!;
    private Button _endActivationButton = null!;

    private Control _awaitingTargetSection = null!;
    private Label _awaitingTargetLabel = null!;
    private Button _cancelButton = null!;

    private Label _resultLabel = null!;
    private Button _rollColumnButton = null!;
    private Label _statusLabel = null!;

    private Board _board = null!;
    private ApiSettings _apiSettings = null!;

    private List<Dto.Spell> _attackerSpells = new();

    private bool _awaitingTarget;
    private Guid _actingModelId;
    private PendingActionType _pendingActionType;
    private Dto.Spell? _pendingSpell;

    private Dto.ModelInstance? _pendingTargetModel;
    private Dto.UnitDefinition? _pendingTargetUnit;
    private int _pendingDamageAmount;
    private bool _pendingInflictsKnockdown;

    private bool _isDraggingPanel;
    private Vector2 _dragGrabOffset;

    public override void _Ready()
    {
        _panelRoot = GetNode<Control>("Panel");
        _headerLabel = GetNode<Label>("Panel/VBoxContainer/HeaderLabel");
        _alreadyActivatedLabel = GetNode<Label>("Panel/VBoxContainer/AlreadyActivatedLabel");

        _actionsSection = GetNode<Control>("Panel/VBoxContainer/ActionsSection");
        _meleeButton = GetNode<Button>("Panel/VBoxContainer/ActionsSection/MeleeButton");
        _rangedButton = GetNode<Button>("Panel/VBoxContainer/ActionsSection/RangedButton");
        _spellRow = GetNode<Control>("Panel/VBoxContainer/ActionsSection/SpellRow");
        _spellOption = GetNode<OptionButton>("Panel/VBoxContainer/ActionsSection/SpellRow/SpellOption");
        _castSpellButton = GetNode<Button>("Panel/VBoxContainer/ActionsSection/CastSpellButton");
        _endActivationButton = GetNode<Button>("Panel/VBoxContainer/ActionsSection/EndActivationButton");

        _awaitingTargetSection = GetNode<Control>("Panel/VBoxContainer/AwaitingTargetSection");
        _awaitingTargetLabel = GetNode<Label>("Panel/VBoxContainer/AwaitingTargetSection/AwaitingTargetLabel");
        _cancelButton = GetNode<Button>("Panel/VBoxContainer/AwaitingTargetSection/CancelButton");

        _resultLabel = GetNode<Label>("Panel/VBoxContainer/ResultLabel");
        _rollColumnButton = GetNode<Button>("Panel/VBoxContainer/RollColumnButton");
        _statusLabel = GetNode<Label>("Panel/VBoxContainer/StatusLabel");

        _apiSettings = GetNode<ApiSettings>("/root/ApiSettings");
        _board = GetParent<Board>();

        _meleeButton.Pressed += () => BeginTargeting(PendingActionType.Melee);
        _rangedButton.Pressed += () => BeginTargeting(PendingActionType.Ranged);
        _castSpellButton.Pressed += () => BeginTargeting(PendingActionType.Spell);
        _endActivationButton.Pressed += () => _ = EndActivation();
        _cancelButton.Pressed += CancelTargeting;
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
        if (_awaitingTarget)
        {
            var targetId = _board.SelectedModelInstanceId;
            if (targetId.HasValue)
            {
                _ = ResolveTargetSelection(targetId.Value);
            }

            return;
        }

        RenderForSelection();
    }

    private void RenderForSelection()
    {
        if (_pendingTargetModel is not null && _board.GetModelDetails(_pendingTargetModel.Id) is null)
        {
            _pendingTargetModel = null;
            _pendingTargetUnit = null;
            _pendingInflictsKnockdown = false;
        }

        if (_pendingTargetModel is not null)
        {
            _panelRoot.Visible = true;
            _actionsSection.Visible = false;
            _awaitingTargetSection.Visible = false;
            _alreadyActivatedLabel.Visible = false;
            _rollColumnButton.Visible = true;
            return;
        }

        _rollColumnButton.Visible = false;
        _resultLabel.Text = string.Empty;
        _statusLabel.Text = string.Empty;
        _awaitingTargetSection.Visible = false;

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
            _actionsSection.Visible = false;
            _alreadyActivatedLabel.Visible = true;
            return;
        }

        _alreadyActivatedLabel.Visible = false;
        _actionsSection.Visible = true;
        _rangedButton.Visible = unit.RangedWeaponRof > 0;

        _ = LoadSpellsFor(unit);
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

        var hasSpells = _attackerSpells.Count > 0;
        _spellRow.Visible = hasSpells;
        _castSpellButton.Visible = hasSpells;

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

        _actionsSection.Visible = false;
        _awaitingTargetSection.Visible = true;
        _awaitingTargetLabel.Text = $"Click a target on the board for this {actionType} attack.";
        _statusLabel.Text = string.Empty;
    }

    private void CancelTargeting()
    {
        _awaitingTarget = false;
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
            targetId, targetModel, targetUnit, kind, _pendingSpell);

        if (!outcome.Resolved)
        {
            _statusLabel.Text = outcome.BlockedReason;
            return;
        }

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
                _statusLabel.Text = "All systems already destroyed.";
                return;
            }

            _statusLabel.Text = $"Rolled column: {outcome.ColumnName} " +
                                 $"({outcome.BoxesFilled}/{outcome.TotalBoxes})" +
                                 (outcome.AllDestroyed ? " - DESTROYED" : string.Empty);

            _pendingTargetModel = null;
            _pendingTargetUnit = null;
            _pendingInflictsKnockdown = false;
        }
        finally
        {
            _rollColumnButton.Disabled = false;
        }
    }
}
