using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using WarmachineClient.Autoload;
using WarmachineClient.Rules;
using WarmachineClient.Api.Dto;

namespace WarmachineClient.Scenes.Board;

public partial class ModelInstanceView : Node2D
{
    [Signal]
    public delegate void SelectedEventHandler(ModelInstanceView view);

    private Label _label = null!;
    private Area2D _hoverArea = null!;
    private CircleShape2D _hoverCircle = null!;
    private ModelInstance? _model;
    private Board? _board;
    private float _radius = 20f;
    private Color _color = Colors.White;
    private bool _selected;
    private bool _dragging;
    private bool _dragIsBlocked;
    private Vector2 _dragStartWorldPos;
    private float _dragMaxDistanceMm;
    private bool _deploymentMode;
    private DeploymentZone? _dragZone;

    public Guid ModelId => _model?.Id ?? Guid.Empty;

    public override void _Ready()
    {
        _label = GetNode<Label>("Label");
        _hoverArea = GetNode<Area2D>("HoverArea");
        _hoverCircle = (CircleShape2D)GetNode<CollisionShape2D>("HoverArea/CollisionShape").Shape;

        _label.Visible = false;
        _hoverArea.MouseEntered += () => _label.Visible = true;
        _hoverArea.MouseExited += () => _label.Visible = false;
        _hoverArea.InputEvent += OnHoverAreaInputEvent;
    }

    public void SetModel(ModelInstance model, UnitDefinition unit, Color color, string designation, Board board)
    {
        _model = model;
        _board = board;
        _color = color;
        _radius = (float)Units.BaseRadiusMm(unit.BaseSize);

        Position = new Vector2((float)model.X, (float)model.Y) * Board.PixelsPerUnit;

        var pixelRadius = _radius * Board.PixelsPerUnit;
        _hoverCircle.Radius = pixelRadius;
        _label.Text = $"{unit.Name} {designation}";
        _label.Position = new Vector2(-50f, pixelRadius + 2f);
        QueueRedraw();
    }

    public void SetSelected(bool selected)
    {
        _selected = selected;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (_model is null)
        {
            return;
        }

        var pixelRadius = _radius * Board.PixelsPerUnit;
        var fillColor = _model.HasActivated ? _color.Lerp(Colors.Gray, 0.6f) : _color;
        if (_dragIsBlocked)
        {
            fillColor = fillColor.Lerp(Colors.Red, 0.7f);
        }

        DrawCircle(Vector2.Zero, pixelRadius, fillColor);
        DrawArc(Vector2.Zero, pixelRadius, 0, Mathf.Tau, 32, Colors.Black, 1.5f);

        if (_selected)
        {
            DrawArc(Vector2.Zero, pixelRadius + 4f, 0, Mathf.Tau, 32, Colors.Yellow, 3f);
        }
    }

    private void OnHoverAreaInputEvent(Node viewport, InputEvent @event, long shapeIdx)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
        {
            EmitSignal(SignalName.Selected, this);

            if (_board is null || _model is null)
            {
                return;
            }

            if (_board.Session?.Status == SessionStatus.Setup)
            {
                _dragging = true;
                _deploymentMode = true;
                _dragStartWorldPos = new Vector2((float)_model.X, (float)_model.Y);
                var participant = _board.GetParticipantForModel(_model.Id);
                _dragZone = participant is null ? null : DeploymentRules.GetZoneForParticipant(participant, _board.DeploymentZones);
            }
            else if (_board.TryGetMovementAllowance(_model.Id, out var maxMm))
            {
                _dragging = true;
                _deploymentMode = false;
                _dragStartWorldPos = new Vector2((float)_model.X, (float)_model.Y);
                _dragMaxDistanceMm = maxMm;
            }
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!_dragging)
        {
            return;
        }

        switch (@event)
        {
            case InputEventMouseMotion:
                var candidateWorld = GetGlobalMousePosition() / Board.PixelsPerUnit;

                if (!_deploymentMode)
                {
                    var effectiveBudgetMm = _board is null
                        ? _dragMaxDistanceMm
                        : TerrainEffects.GetEffectiveMovementBudgetMm(_dragStartWorldPos, candidateWorld, _dragMaxDistanceMm, _radius, _board.Terrain);
                    var offset = candidateWorld - _dragStartWorldPos;
                    if (offset.Length() > effectiveBudgetMm)
                    {
                        candidateWorld = _dragStartWorldPos + offset.Normalized() * effectiveBudgetMm;
                    }
                }

                GlobalPosition = candidateWorld * Board.PixelsPerUnit;
                _dragIsBlocked = !MovementValidator.IsMoveClear(
                    _dragStartWorldPos, candidateWorld, _radius, GetObstructions());
                if (_deploymentMode && _dragZone is not null && !DeploymentRules.IsFullyInsideZone(candidateWorld, _radius, _dragZone))
                {
                    _dragIsBlocked = true;
                }

                QueueRedraw();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false }:
                _dragging = false;
                _dragIsBlocked = false;
                _ = CommitPosition();
                break;
        }
    }

    private IEnumerable<MovementValidator.Obstruction> GetObstructions()
    {
        if (_board is null || _model is null)
        {
            yield break;
        }

        foreach (var (otherModel, otherUnit) in _board.GetOtherModelDetails(_model.Id))
        {
            yield return new MovementValidator.Obstruction(
                new Vector2((float)otherModel.X, (float)otherModel.Y),
                (float)Units.BaseRadiusMm(otherUnit.BaseSize),
                otherModel.Id);
        }
    }

    private async Task CommitPosition()
    {
        if (_model is null)
        {
            return;
        }

        var worldPos = GlobalPosition / Board.PixelsPerUnit;

        if (!_deploymentMode)
        {
            var effectiveBudgetMm = _board is null
                ? _dragMaxDistanceMm
                : TerrainEffects.GetEffectiveMovementBudgetMm(_dragStartWorldPos, worldPos, _dragMaxDistanceMm, _radius, _board.Terrain);

            if ((worldPos - _dragStartWorldPos).Length() > effectiveBudgetMm)
            {
                GD.Print($"Rejected move for {_model.Id}: exceeds movement allowance.");
                Position = new Vector2((float)_model.X, (float)_model.Y) * Board.PixelsPerUnit;
                QueueRedraw();
                return;
            }
        }

        if (_deploymentMode && _dragZone is not null && !DeploymentRules.IsFullyInsideZone(worldPos, _radius, _dragZone))
        {
            GD.Print($"Rejected move for {_model.Id}: outside its deployment zone.");
            Position = new Vector2((float)_model.X, (float)_model.Y) * Board.PixelsPerUnit;
            QueueRedraw();
            return;
        }

        if (!MovementValidator.IsMoveClear(_dragStartWorldPos, worldPos, _radius, GetObstructions()))
        {
            GD.Print($"Rejected move for {_model.Id}: path blocked by another model's base.");
            Position = new Vector2((float)_model.X, (float)_model.Y) * Board.PixelsPerUnit;
            QueueRedraw();
            return;
        }

        var apiSettings = GetNode<ApiSettings>("/root/ApiSettings");

        try
        {
            await apiSettings.Client.PatchAsync($"/api/models/{_model.Id}/position", new
            {
                x = worldPos.X,
                y = worldPos.Y,
                facing = _model.Facing
            });
            _model.X = worldPos.X;
            _model.Y = worldPos.Y;
        }
        catch (Exception)
        {
            Position = new Vector2((float)_model.X, (float)_model.Y) * Board.PixelsPerUnit;
            QueueRedraw();
        }
    }
}
