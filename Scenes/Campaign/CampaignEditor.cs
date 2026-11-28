using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WarmachineClient.Autoload;
using Dto = WarmachineClient.Api.Dto;

namespace WarmachineClient.Scenes.Campaign;

public partial class CampaignEditor : Control
{
    private Label _titleLabel = null!;
    private LineEdit _nameInput = null!;
    private LineEdit _descriptionInput = null!;
    private Button _saveButton = null!;
    private Button _deleteButton = null!;
    private Button _trackProgressButton = null!;
    private Button _backButton = null!;
    private Label _statusLabel = null!;

    private Control _missionsSection = null!;
    private ItemList _missionsList = null!;
    private Button _addMissionButton = null!;
    private Button _removeMissionButton = null!;
    private Label _missionsStatusLabel = null!;
    private CampaignMissionEditor _missionEditor = null!;

    private ApiSettings _apiSettings = null!;
    private CatalogState _catalogState = null!;

    private List<Dto.CampaignScenario> _missions = new();
    private readonly Dictionary<Guid, string> _scenarioNames = new();
    private Dto.Campaign? _campaign;

    public override void _Ready()
    {
        _titleLabel = GetNode<Label>("VBoxContainer/TitleLabel");
        _nameInput = GetNode<LineEdit>("VBoxContainer/NameRow/NameInput");
        _descriptionInput = GetNode<LineEdit>("VBoxContainer/DescriptionRow/DescriptionInput");
        _saveButton = GetNode<Button>("VBoxContainer/ButtonRow/SaveButton");
        _deleteButton = GetNode<Button>("VBoxContainer/ButtonRow/DeleteButton");
        _trackProgressButton = GetNode<Button>("VBoxContainer/ButtonRow/TrackProgressButton");
        _backButton = GetNode<Button>("VBoxContainer/ButtonRow/BackButton");
        _statusLabel = GetNode<Label>("VBoxContainer/StatusLabel");

        _missionsSection = GetNode<Control>("VBoxContainer/MissionsSection");
        _missionsList = GetNode<ItemList>("VBoxContainer/MissionsSection/MissionsList");
        _addMissionButton = GetNode<Button>("VBoxContainer/MissionsSection/MissionButtonRow/AddMissionButton");
        _removeMissionButton = GetNode<Button>("VBoxContainer/MissionsSection/MissionButtonRow/RemoveMissionButton");
        _missionsStatusLabel = GetNode<Label>("VBoxContainer/MissionsSection/MissionsStatusLabel");
        _missionEditor = GetNode<CampaignMissionEditor>("MissionEditorPopup");

        _apiSettings = GetNode<ApiSettings>("/root/ApiSettings");
        _catalogState = GetNode<CatalogState>("/root/CatalogState");

        _saveButton.Pressed += () => _ = Save();
        _deleteButton.Pressed += () => _ = Delete();
        _trackProgressButton.Pressed += () =>
            GetTree().ChangeSceneToFile("res://Scenes/Campaign/CampaignProgressView.tscn");
        _backButton.Pressed += () => GetTree().ChangeSceneToFile("res://Scenes/Campaign/CampaignList.tscn");
        _addMissionButton.Pressed += OnAddMissionPressed;
        _removeMissionButton.Pressed += () => _ = RemoveSelectedMission();
        _missionsList.ItemActivated += OnMissionActivated;
        _missionEditor.Connect(CampaignMissionEditor.SignalName.Saved, Callable.From(() => _ = LoadMissions()));

        _ = Load();
    }

    private async Task Load()
    {
        _statusLabel.Text = "Loading...";
        try
        {
            var campaignId = _catalogState.SelectedCampaignId;
            if (campaignId.HasValue)
            {
                _campaign = await _apiSettings.Client.GetAsync<Dto.Campaign>($"/api/campaigns/{campaignId}");
                _titleLabel.Text = $"Editing: {_campaign.Name}";
                _nameInput.Text = _campaign.Name;
                _descriptionInput.Text = _campaign.Description;

                _deleteButton.Visible = true;
                _trackProgressButton.Visible = true;
                _missionsSection.Visible = true;
                await LoadMissions();
            }
            else
            {
                _titleLabel.Text = "New campaign";
                _deleteButton.Visible = false;
                _trackProgressButton.Visible = false;
                _missionsSection.Visible = false;
            }

            _statusLabel.Text = string.Empty;
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Failed: {ex.Message}";
        }
    }

    private async Task LoadMissions()
    {
        if (_campaign is null)
        {
            return;
        }

        _missionsStatusLabel.Text = "Loading missions...";
        try
        {
            _missions = await _apiSettings.Client.GetAsync<List<Dto.CampaignScenario>>(
                $"/api/campaigns/{_campaign.Id}/scenarios");

            _missionsList.Clear();
            foreach (var mission in _missions)
            {
                var scenarioName = await ResolveScenarioName(mission.ScenarioId);
                var label = string.IsNullOrWhiteSpace(mission.MissionName) ? scenarioName : mission.MissionName;
                _missionsList.AddItem($"{mission.SequenceOrder}. {label}");
            }

            _missionsStatusLabel.Text = _missions.Count == 0 ? "No missions yet." : string.Empty;
        }
        catch (Exception ex)
        {
            _missionsStatusLabel.Text = $"Failed: {ex.Message}";
        }
    }

    private async Task<string> ResolveScenarioName(Guid scenarioId)
    {
        if (_scenarioNames.TryGetValue(scenarioId, out var cached))
        {
            return cached;
        }

        try
        {
            var scenario = await _apiSettings.Client.GetAsync<Dto.Scenario>($"/api/scenarios/{scenarioId}");
            _scenarioNames[scenarioId] = scenario.Name;
            return scenario.Name;
        }
        catch (Exception)
        {
            return "Unknown";
        }
    }

    private void OnAddMissionPressed()
    {
        if (_campaign is null)
        {
            return;
        }

        var nextSequenceOrder = _missions.Count == 0 ? 0 : _missions.Max(m => m.SequenceOrder) + 1;
        _missionEditor.PopupCentered(new Vector2I(400, 260));
        _ = _missionEditor.Configure(_campaign.Id, nextSequenceOrder, existingMission: null);
    }

    private void OnMissionActivated(long index)
    {
        if (_campaign is null)
        {
            return;
        }

        var mission = _missions[(int)index];
        _missionEditor.PopupCentered(new Vector2I(400, 260));
        _ = _missionEditor.Configure(_campaign.Id, mission.SequenceOrder, mission);
    }

    private async Task RemoveSelectedMission()
    {
        var selected = _missionsList.GetSelectedItems();
        if (selected.Length == 0)
        {
            return;
        }

        var mission = _missions[selected[0]];
        try
        {
            await _apiSettings.Client.DeleteAsync($"/api/campaign-scenarios/{mission.Id}");
            await LoadMissions();
        }
        catch (Exception ex)
        {
            _missionsStatusLabel.Text = $"Failed: {ex.Message}";
        }
    }

    private async Task Save()
    {
        var name = _nameInput.Text.Trim();
        if (string.IsNullOrEmpty(name))
        {
            _statusLabel.Text = "Name is required.";
            return;
        }

        var description = _descriptionInput.Text.Trim();

        _statusLabel.Text = "Saving...";
        _saveButton.Disabled = true;

        try
        {
            if (_campaign is null)
            {
                var created = await _apiSettings.Client.PostAsync<Dto.Campaign>("/api/campaigns", new
                {
                    name,
                    description
                });
                _campaign = created;
                _catalogState.SelectedCampaignId = created.Id;
                _titleLabel.Text = $"Editing: {created.Name}";
                _deleteButton.Visible = true;
                _trackProgressButton.Visible = true;
                _missionsSection.Visible = true;
                _statusLabel.Text = "Created.";
                await LoadMissions();
            }
            else
            {
                var updated = new Dto.Campaign
                {
                    Id = _campaign.Id,
                    Name = name,
                    Description = description,
                    CreatedAt = _campaign.CreatedAt,
                    UpdatedAt = _campaign.UpdatedAt
                };

                await _apiSettings.Client.PutAsync($"/api/campaigns/{_campaign.Id}", updated);
                _campaign = await _apiSettings.Client.GetAsync<Dto.Campaign>($"/api/campaigns/{_campaign.Id}");
                _titleLabel.Text = $"Editing: {_campaign.Name}";
                _statusLabel.Text = "Saved.";
            }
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

    private async Task Delete()
    {
        if (_campaign is null)
        {
            return;
        }

        _statusLabel.Text = "Deleting...";
        _deleteButton.Disabled = true;

        try
        {
            await _apiSettings.Client.DeleteAsync($"/api/campaigns/{_campaign.Id}");
            GetTree().ChangeSceneToFile("res://Scenes/Campaign/CampaignList.tscn");
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Failed: {ex.Message}";
            _deleteButton.Disabled = false;
        }
    }
}
