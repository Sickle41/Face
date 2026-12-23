using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WarmachineClient.Api;
using WarmachineClient.Autoload;
using Dto = WarmachineClient.Api.Dto;

namespace WarmachineClient.Scenes.Board;

public partial class RoundControlsPanel : CanvasLayer
{
    private Label _statusRoundLabel = null!;
    private Button _beginGameButton = null!;
    private Button _advanceRoundButton = null!;
    private OptionButton _activeParticipantOption = null!;
    private Control _aiTurnSection = null!;
    private Button _nextAiActionButton = null!;
    private Label _aiTurnStatusLabel = null!;
    private VBoxContainer _participantsVpList = null!;
    private Button _summaryButton = null!;
    private Label _statusLabel = null!;

    private Board _board = null!;
    private ApiSettings _apiSettings = null!;
    private AiTurnController _aiTurnController = null!;
    private readonly List<Dto.GameParticipant> _participantOptionsOrder = new();

    public override void _Ready()
    {
        _statusRoundLabel = GetNode<Label>("Panel/VBoxContainer/StatusRoundLabel");
        _beginGameButton = GetNode<Button>("Panel/VBoxContainer/BeginGameButton");
        _advanceRoundButton = GetNode<Button>("Panel/VBoxContainer/AdvanceRoundButton");
        _activeParticipantOption = GetNode<OptionButton>(
            "Panel/VBoxContainer/ActiveParticipantRow/ActiveParticipantOption");
        _aiTurnSection = GetNode<Control>("Panel/VBoxContainer/AiTurnSection");
        _nextAiActionButton = GetNode<Button>("Panel/VBoxContainer/AiTurnSection/NextAiActionButton");
        _aiTurnStatusLabel = GetNode<Label>("Panel/VBoxContainer/AiTurnSection/AiTurnStatusLabel");
        _participantsVpList = GetNode<VBoxContainer>("Panel/VBoxContainer/ParticipantsVpList");
        _summaryButton = GetNode<Button>("Panel/VBoxContainer/SummaryButton");
        _statusLabel = GetNode<Label>("Panel/VBoxContainer/StatusLabel");

        _apiSettings = GetNode<ApiSettings>("/root/ApiSettings");
        _board = GetParent<Board>();
        _aiTurnController = new AiTurnController(_board, _apiSettings.Client);

        _beginGameButton.Pressed += () => _ = BeginGame();
        _advanceRoundButton.Pressed += () => _ = AdvanceRound();
        _activeParticipantOption.ItemSelected += index => _ = SetActiveParticipant((int)index);
        _nextAiActionButton.Pressed += () => _ = RunNextAiAction();
        _summaryButton.Pressed += () => GetTree().ChangeSceneToFile("res://Scenes/Session/SessionSummaryView.tscn");

        _board.Connect(Board.SignalName.BoardStateChanged, Callable.From(Refresh));
    }

    private void Refresh()
    {
        var session = _board.Session;
        if (session is null)
        {
            return;
        }

        _statusRoundLabel.Text = $"Status: {session.Status}  Round: {session.CurrentRound}";

        var inSetup = session.Status == Dto.SessionStatus.Setup;
        _beginGameButton.Visible = inSetup;
        _advanceRoundButton.Visible = !inSetup;
        _activeParticipantOption.Visible = !inSetup;

        _activeParticipantOption.Clear();
        _participantOptionsOrder.Clear();

        foreach (var participant in _board.Participants)
        {
            _activeParticipantOption.AddItem(_board.GetArmyName(participant.ArmyId));
            _participantOptionsOrder.Add(participant);

            if (session.ActiveParticipantId == participant.Id)
            {
                _activeParticipantOption.Selected = _participantOptionsOrder.Count - 1;
            }
        }

        var activeParticipant = _board.Participants.FirstOrDefault(p => p.Id == session.ActiveParticipantId);
        _aiTurnSection.Visible = activeParticipant?.IsAiControlled ?? false;
        if (!_aiTurnSection.Visible)
        {
            _aiTurnStatusLabel.Text = string.Empty;
        }

        foreach (var child in _participantsVpList.GetChildren())
        {
            child.QueueFree();
        }

        foreach (var participant in _board.Participants)
        {
            var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            row.AddChild(new Label
            {
                Text = $"{_board.GetArmyName(participant.ArmyId)}: {participant.VictoryPoints} VP",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            });

            var scoreButton = new Button { Text = "+1 VP" };
            var participantId = participant.Id;
            scoreButton.Pressed += () => _ = AddScore(participantId);
            row.AddChild(scoreButton);

            _participantsVpList.AddChild(row);
        }
    }

    private async Task BeginGame()
    {
        var session = _board.Session;
        if (session is null)
        {
            return;
        }

        _statusLabel.Text = "Beginning game...";
        _beginGameButton.Disabled = true;

        try
        {
            await _apiSettings.Client.PostAsync($"/api/sessions/{session.Id}/start");
            await _board.RefreshSession();
            _statusLabel.Text = "Game started.";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Failed: {ex.Message}";
        }
        finally
        {
            _beginGameButton.Disabled = false;
        }
    }

    private async Task AdvanceRound()
    {
        var session = _board.Session;
        if (session is null)
        {
            return;
        }

        _statusLabel.Text = "Advancing...";
        _advanceRoundButton.Disabled = true;

        try
        {
            await _apiSettings.Client.PutAsync($"/api/sessions/{session.Id}", BuildSessionBody(
                session, session.CurrentRound + 1, session.ActiveParticipantId));
            await _apiSettings.Client.PostAsync($"/api/sessions/{session.Id}/reset-activations");

            await _board.RefreshSession();
            await _board.RefreshModels();
            _statusLabel.Text = "Round advanced.";
        }
        catch (ApiException ex) when (ex.Status == 409)
        {
            _statusLabel.Text = "Session changed elsewhere - reload and retry.";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Failed: {ex.Message}";
        }
        finally
        {
            _advanceRoundButton.Disabled = false;
        }
    }

    private async Task SetActiveParticipant(int index)
    {
        var session = _board.Session;
        if (session is null || index < 0 || index >= _participantOptionsOrder.Count)
        {
            return;
        }

        var participant = _participantOptionsOrder[index];

        _statusLabel.Text = "Updating...";
        try
        {
            await _apiSettings.Client.PutAsync($"/api/sessions/{session.Id}", BuildSessionBody(
                session, session.CurrentRound, participant.Id));

            await _board.RefreshSession();
            _statusLabel.Text = "Active participant set.";
        }
        catch (ApiException ex) when (ex.Status == 409)
        {
            _statusLabel.Text = "Session changed elsewhere - reload and retry.";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Failed: {ex.Message}";
        }
    }

    private async Task RunNextAiAction()
    {
        if (_board.Session?.ActiveParticipantId is not Guid activeParticipantId)
        {
            return;
        }

        _nextAiActionButton.Disabled = true;
        try
        {
            _aiTurnStatusLabel.Text = await _aiTurnController.RunNextActionAsync(activeParticipantId);
        }
        catch (Exception ex)
        {
            _aiTurnStatusLabel.Text = $"Failed: {ex.Message}";
        }
        finally
        {
            _nextAiActionButton.Disabled = false;
        }
    }

    private async Task AddScore(Guid participantId)
    {
        _statusLabel.Text = "Scoring...";
        try
        {
            await _apiSettings.Client.PostAsync($"/api/participants/{participantId}/score", new { points = 1 });
            await _board.RefreshParticipants();
            _statusLabel.Text = "Scored.";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Failed: {ex.Message}";
        }
    }

    private static object BuildSessionBody(Dto.GameSession session, int currentRound, Guid? activeParticipantId) => new
    {
        id = session.Id,
        mapId = session.MapId,
        scenarioId = session.ScenarioId,
        status = session.Status,
        currentRound,
        activeParticipantId,
        createdAt = session.CreatedAt,
        updatedAt = session.UpdatedAt,
        concurrencyToken = session.ConcurrencyToken
    };
}
