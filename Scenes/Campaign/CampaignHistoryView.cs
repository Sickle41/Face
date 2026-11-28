using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WarmachineClient.Autoload;
using Dto = WarmachineClient.Api.Dto;

namespace WarmachineClient.Scenes.Campaign;

public partial class CampaignHistoryView : Control
{
    private Label _titleLabel = null!;
    private Label _tallyLabel = null!;
    private ItemList _historyList = null!;
    private Button _backButton = null!;
    private Label _statusLabel = null!;

    private ApiSettings _apiSettings = null!;
    private CatalogState _catalogState = null!;

    public override void _Ready()
    {
        _titleLabel = GetNode<Label>("VBoxContainer/TitleLabel");
        _tallyLabel = GetNode<Label>("VBoxContainer/TallyLabel");
        _historyList = GetNode<ItemList>("VBoxContainer/HistoryList");
        _backButton = GetNode<Button>("VBoxContainer/BackButton");
        _statusLabel = GetNode<Label>("VBoxContainer/StatusLabel");

        _apiSettings = GetNode<ApiSettings>("/root/ApiSettings");
        _catalogState = GetNode<CatalogState>("/root/CatalogState");

        _backButton.Pressed += () => GetTree().ChangeSceneToFile("res://Scenes/Campaign/CampaignProgressView.tscn");

        _ = Load();
    }

    private async Task Load()
    {
        if (!_catalogState.SelectedCampaignProgressId.HasValue)
        {
            _statusLabel.Text = "No campaign progress selected.";
            return;
        }

        var progressId = _catalogState.SelectedCampaignProgressId.Value;
        _statusLabel.Text = "Loading...";

        try
        {
            var progress = await _apiSettings.Client.GetAsync<Dto.CampaignProgress>(
                $"/api/campaign-progress/{progressId}");

            var army = await _apiSettings.Client.GetAsync<Dto.Army>($"/api/armies/{progress.ArmyId}");
            _titleLabel.Text = $"Campaign History: {army.Name}";
            _tallyLabel.Text = $"{progress.Wins} wins / {progress.Losses} losses";

            var missions = await _apiSettings.Client.GetAsync<List<Dto.CampaignScenario>>(
                $"/api/campaigns/{progress.CampaignId}/scenarios");
            var scenarios = await _apiSettings.Client.GetAsync<List<Dto.Scenario>>("/api/scenarios");

            var results = await _apiSettings.Client.GetAsync<List<Dto.CampaignResult>>(
                $"/api/campaign-progress/{progressId}/results");

            _historyList.Clear();
            foreach (var result in results)
            {
                var mission = missions.FirstOrDefault(m => m.Id == result.CampaignScenarioId);
                var scenarioName = mission is null
                    ? "Unknown"
                    : scenarios.FirstOrDefault(s => s.Id == mission.ScenarioId)?.Name ?? "Unknown";
                var missionLabel = mission is null
                    ? "Unknown mission"
                    : string.IsNullOrWhiteSpace(mission.MissionName) ? scenarioName : mission.MissionName;
                var sequenceOrder = mission?.SequenceOrder ?? 0;

                _historyList.AddItem($"{sequenceOrder}. {missionLabel}: {(result.Won ? "Won" : "Lost")}");
            }

            _statusLabel.Text = results.Count == 0 ? "No missions played yet." : string.Empty;
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Failed: {ex.Message}";
        }
    }
}
