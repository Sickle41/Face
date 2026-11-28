using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using WarmachineClient.Autoload;
using Dto = WarmachineClient.Api.Dto;

namespace WarmachineClient.Scenes.Campaign;

public partial class CampaignMissionEditor : PopupPanel
{
    [Signal]
    public delegate void SavedEventHandler();

    private OptionButton _scenarioOption = null!;
    private OptionButton _mapOption = null!;
    private LineEdit _missionNameInput = null!;
    private SpinBox _sequenceOrderInput = null!;
    private Button _saveButton = null!;
    private Button _cancelButton = null!;
    private Label _statusLabel = null!;

    private ApiSettings _apiSettings = null!;

    private Guid _campaignId;
    private List<Dto.Scenario> _scenarios = new();
    private List<Dto.Map> _maps = new();
    private Dto.CampaignScenario? _existingMission;

    public override void _Ready()
    {
        _scenarioOption = GetNode<OptionButton>("VBoxContainer/ScenarioRow/ScenarioOption");
        _mapOption = GetNode<OptionButton>("VBoxContainer/MapRow/MapOption");
        _missionNameInput = GetNode<LineEdit>("VBoxContainer/MissionNameRow/MissionNameInput");
        _sequenceOrderInput = GetNode<SpinBox>("VBoxContainer/SequenceOrderRow/SequenceOrderInput");
        _saveButton = GetNode<Button>("VBoxContainer/ButtonRow/SaveButton");
        _cancelButton = GetNode<Button>("VBoxContainer/ButtonRow/CancelButton");
        _statusLabel = GetNode<Label>("VBoxContainer/StatusLabel");
        _apiSettings = GetNode<ApiSettings>("/root/ApiSettings");

        _saveButton.Pressed += () => _ = Save();
        _cancelButton.Pressed += Hide;
    }

    public async Task Configure(Guid campaignId, int nextSequenceOrder, Dto.CampaignScenario? existingMission)
    {
        _campaignId = campaignId;
        _existingMission = existingMission;
        _statusLabel.Text = "Loading...";

        try
        {
            _scenarios = await _apiSettings.Client.GetAsync<List<Dto.Scenario>>("/api/scenarios");
            _scenarioOption.Clear();
            foreach (var scenario in _scenarios)
            {
                _scenarioOption.AddItem(scenario.Name);
            }

            _maps = await _apiSettings.Client.GetAsync<List<Dto.Map>>("/api/maps");
            _mapOption.Clear();
            foreach (var map in _maps)
            {
                _mapOption.AddItem(map.Name);
            }

            if (existingMission is not null)
            {
                var scenarioIndex = _scenarios.FindIndex(s => s.Id == existingMission.ScenarioId);
                if (scenarioIndex >= 0)
                {
                    _scenarioOption.Selected = scenarioIndex;
                }

                var mapIndex = _maps.FindIndex(m => m.Id == existingMission.MapId);
                if (mapIndex >= 0)
                {
                    _mapOption.Selected = mapIndex;
                }

                _missionNameInput.Text = existingMission.MissionName;
                _sequenceOrderInput.Value = existingMission.SequenceOrder;
            }
            else
            {
                _missionNameInput.Text = string.Empty;
                _sequenceOrderInput.Value = nextSequenceOrder;
            }

            _statusLabel.Text = string.Empty;
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Failed: {ex.Message}";
        }
    }

    private async Task Save()
    {
        if (_scenarioOption.Selected < 0 || _scenarioOption.Selected >= _scenarios.Count)
        {
            _statusLabel.Text = "Select a scenario.";
            return;
        }

        if (_mapOption.Selected < 0 || _mapOption.Selected >= _maps.Count)
        {
            _statusLabel.Text = "Select a map.";
            return;
        }

        var scenarioId = _scenarios[_scenarioOption.Selected].Id;
        var mapId = _maps[_mapOption.Selected].Id;
        var missionName = _missionNameInput.Text.Trim();
        var sequenceOrder = (int)_sequenceOrderInput.Value;

        _statusLabel.Text = "Saving...";
        _saveButton.Disabled = true;

        try
        {
            if (_existingMission is null)
            {
                await _apiSettings.Client.PostAsync<Dto.CampaignScenario>(
                    $"/api/campaigns/{_campaignId}/scenarios", new
                    {
                        scenarioId,
                        mapId,
                        sequenceOrder,
                        missionName
                    });
            }
            else
            {
                await _apiSettings.Client.PutAsync($"/api/campaign-scenarios/{_existingMission.Id}", new
                {
                    id = _existingMission.Id,
                    campaignId = _campaignId,
                    scenarioId,
                    mapId,
                    sequenceOrder,
                    missionName
                });
            }

            EmitSignal(SignalName.Saved);
            Hide();
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Failed: {ex.Message}";
        }
        finally
        {
            _saveButton.Disabled = false;
        }
    }
}
