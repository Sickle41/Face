using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WarmachineClient.Autoload;
using Dto = WarmachineClient.Api.Dto;

namespace WarmachineClient.Scenes.Campaign;

public partial class CampaignProgressView : Control
{
    private Label _titleLabel = null!;
    private Button _backButton = null!;

    private ItemList _progressList = null!;
    private OptionButton _armyOption = null!;
    private Button _startProgressButton = null!;
    private Label _progressStatusLabel = null!;

    private Control _missionSection = null!;
    private Label _missionInfoLabel = null!;
    private Button _createSessionButton = null!;
    private Button _recordWinButton = null!;
    private Button _recordLossButton = null!;
    private Button _viewHistoryButton = null!;
    private Label _missionStatusLabel = null!;

    private ApiSettings _apiSettings = null!;
    private CatalogState _catalogState = null!;

    private Guid _campaignId;
    private List<Dto.Map> _maps = new();
    private List<Dto.Scenario> _scenarios = new();
    private List<Dto.CampaignScenario> _missions = new();
    private List<Dto.Army> _armies = new();
    private Dictionary<Guid, string> _armyNames = new();
    private List<Dto.CampaignProgress> _progressRows = new();
    private Dto.CampaignProgress? _selectedProgress;

    public override void _Ready()
    {
        _titleLabel = GetNode<Label>("VBoxContainer/TitleLabel");
        _backButton = GetNode<Button>("VBoxContainer/BackButton");

        _progressList = GetNode<ItemList>("VBoxContainer/ProgressSection/ProgressList");
        _armyOption = GetNode<OptionButton>("VBoxContainer/ProgressSection/StartProgressRow/ArmyOption");
        _startProgressButton = GetNode<Button>("VBoxContainer/ProgressSection/StartProgressRow/StartProgressButton");
        _progressStatusLabel = GetNode<Label>("VBoxContainer/ProgressSection/ProgressStatusLabel");

        _missionSection = GetNode<Control>("VBoxContainer/MissionSection");
        _missionInfoLabel = GetNode<Label>("VBoxContainer/MissionSection/MissionInfoLabel");
        _createSessionButton = GetNode<Button>("VBoxContainer/MissionSection/CreateSessionButton");
        _recordWinButton = GetNode<Button>("VBoxContainer/MissionSection/RecordWinButton");
        _recordLossButton = GetNode<Button>("VBoxContainer/MissionSection/RecordLossButton");
        _viewHistoryButton = GetNode<Button>("VBoxContainer/MissionSection/ViewHistoryButton");
        _missionStatusLabel = GetNode<Label>("VBoxContainer/MissionSection/MissionStatusLabel");

        _apiSettings = GetNode<ApiSettings>("/root/ApiSettings");
        _catalogState = GetNode<CatalogState>("/root/CatalogState");

        _backButton.Pressed += () => GetTree().ChangeSceneToFile("res://Scenes/Campaign/CampaignEditor.tscn");
        _startProgressButton.Pressed += () => _ = StartProgress();
        _progressList.ItemSelected += OnProgressSelected;
        _createSessionButton.Pressed += () => _ = CreateSessionForMission();
        _recordWinButton.Pressed += () => _ = RecordOutcome(won: true);
        _recordLossButton.Pressed += () => _ = RecordOutcome(won: false);
        _viewHistoryButton.Pressed += OnViewHistoryPressed;

        _missionSection.Visible = false;

        _ = Load();
    }

    private async Task Load()
    {
        if (!_catalogState.SelectedCampaignId.HasValue)
        {
            _progressStatusLabel.Text = "No campaign selected.";
            return;
        }

        _campaignId = _catalogState.SelectedCampaignId.Value;
        _progressStatusLabel.Text = "Loading...";

        try
        {
            var campaign = await _apiSettings.Client.GetAsync<Dto.Campaign>($"/api/campaigns/{_campaignId}");
            _titleLabel.Text = $"Campaign Progress: {campaign.Name}";

            _maps = await _apiSettings.Client.GetAsync<List<Dto.Map>>("/api/maps");
            _scenarios = await _apiSettings.Client.GetAsync<List<Dto.Scenario>>("/api/scenarios");
            _missions = await _apiSettings.Client.GetAsync<List<Dto.CampaignScenario>>(
                $"/api/campaigns/{_campaignId}/scenarios");

            var armyResult = await _apiSettings.Client.GetAsync<Dto.PagedResult<Dto.Army>>("/api/armies?pageSize=200");
            _armies = armyResult.Items;
            _armyNames = _armies.ToDictionary(a => a.Id, a => a.Name);

            _armyOption.Clear();
            foreach (var army in _armies)
            {
                _armyOption.AddItem(army.Name);
            }

            await LoadProgress();

            _progressStatusLabel.Text = string.Empty;
        }
        catch (Exception ex)
        {
            _progressStatusLabel.Text = $"Failed: {ex.Message}";
        }
    }

    private async Task LoadProgress()
    {
        try
        {
            _progressRows = await _apiSettings.Client.GetAsync<List<Dto.CampaignProgress>>(
                $"/api/campaigns/{_campaignId}/progress");

            _progressList.Clear();
            foreach (var progress in _progressRows)
            {
                var armyName = _armyNames.TryGetValue(progress.ArmyId, out var name) ? name : "Unknown";
                var step = _missions.Any(m => m.SequenceOrder == progress.CurrentSequenceOrder)
                    ? $"Mission {progress.CurrentSequenceOrder + 1}"
                    : "Campaign Complete";
                _progressList.AddItem($"{armyName}: {step} ({progress.Wins}W/{progress.Losses}L)");
            }

            _missionSection.Visible = false;
            _selectedProgress = null;
        }
        catch (Exception ex)
        {
            _progressStatusLabel.Text = $"Failed: {ex.Message}";
        }
    }

    private void OnProgressSelected(long index)
    {
        _selectedProgress = _progressRows[(int)index];
        ShowMissionSection();
    }

    private void ShowMissionSection()
    {
        if (_selectedProgress is null)
        {
            return;
        }

        _missionSection.Visible = true;
        _viewHistoryButton.Visible = true;
        var mission = _missions.FirstOrDefault(m => m.SequenceOrder == _selectedProgress.CurrentSequenceOrder);

        if (mission is null)
        {
            _missionInfoLabel.Text =
                $"Campaign Complete\n{_selectedProgress.Wins} wins / {_selectedProgress.Losses} losses";
            _createSessionButton.Visible = false;
            _recordWinButton.Visible = false;
            _recordLossButton.Visible = false;
        }
        else
        {
            var scenarioName = _scenarios.FirstOrDefault(s => s.Id == mission.ScenarioId)?.Name ?? "Unknown";
            var mapName = _maps.FirstOrDefault(m => m.Id == mission.MapId)?.Name ?? "Unknown";
            var missionLabel = string.IsNullOrWhiteSpace(mission.MissionName) ? scenarioName : mission.MissionName;

            _missionInfoLabel.Text =
                $"Mission: {missionLabel}\nScenario: {scenarioName}\nMap: {mapName}";
            _createSessionButton.Visible = true;
            _recordWinButton.Visible = true;
            _recordLossButton.Visible = true;
        }

        _missionStatusLabel.Text = string.Empty;
    }

    private void OnViewHistoryPressed()
    {
        if (_selectedProgress is null)
        {
            return;
        }

        _catalogState.SelectedCampaignProgressId = _selectedProgress.Id;
        GetTree().ChangeSceneToFile("res://Scenes/Campaign/CampaignHistoryView.tscn");
    }

    private async Task StartProgress()
    {
        if (_armyOption.Selected < 0 || _armyOption.Selected >= _armies.Count)
        {
            _progressStatusLabel.Text = "Select an army.";
            return;
        }

        var armyId = _armies[_armyOption.Selected].Id;

        _progressStatusLabel.Text = "Starting...";
        _startProgressButton.Disabled = true;

        try
        {
            await _apiSettings.Client.PostAsync<Dto.CampaignProgress>(
                $"/api/campaigns/{_campaignId}/progress", new { armyId });
            await LoadProgress();
            _progressStatusLabel.Text = string.Empty;
        }
        catch (Exception ex)
        {
            _progressStatusLabel.Text = $"Failed: {ex.Message}";
        }
        finally
        {
            _startProgressButton.Disabled = false;
        }
    }

    private async Task CreateSessionForMission()
    {
        if (_selectedProgress is null)
        {
            return;
        }

        var mission = _missions.FirstOrDefault(m => m.SequenceOrder == _selectedProgress.CurrentSequenceOrder);
        if (mission is null)
        {
            return;
        }

        _missionStatusLabel.Text = "Creating session...";
        try
        {
            var created = await _apiSettings.Client.PostAsync<Dto.GameSession>("/api/sessions", new
            {
                mapId = mission.MapId,
                scenarioId = mission.ScenarioId
            });

            _catalogState.LastCampaignSessionId = created.Id;
            _catalogState.SelectedSessionId = created.Id;
            GetTree().ChangeSceneToFile("res://Scenes/Session/SessionDetail.tscn");
        }
        catch (Exception ex)
        {
            _missionStatusLabel.Text = $"Failed: {ex.Message}";
        }
    }

    private async Task RecordOutcome(bool won)
    {
        if (_selectedProgress is null)
        {
            return;
        }

        var mission = _missions.FirstOrDefault(m => m.SequenceOrder == _selectedProgress.CurrentSequenceOrder);
        if (mission is null)
        {
            return;
        }

        var progressId = _selectedProgress.Id;

        _missionStatusLabel.Text = "Recording...";
        _recordWinButton.Disabled = true;
        _recordLossButton.Disabled = true;

        try
        {
            await _apiSettings.Client.PostAsync<Dto.CampaignResult>(
                $"/api/campaign-progress/{progressId}/results", new
                {
                    campaignScenarioId = mission.Id,
                    gameSessionId = _catalogState.LastCampaignSessionId,
                    won
                });

            await _apiSettings.Client.PostAsync($"/api/campaign-progress/{progressId}/advance", new { won });

            _catalogState.LastCampaignSessionId = null;
            await LoadProgress();
            _missionStatusLabel.Text = "Recorded.";
        }
        catch (Exception ex)
        {
            _missionStatusLabel.Text = $"Failed: {ex.Message}";
        }
        finally
        {
            _recordWinButton.Disabled = false;
            _recordLossButton.Disabled = false;
        }
    }
}
