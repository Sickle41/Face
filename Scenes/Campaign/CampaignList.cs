using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using WarmachineClient.Autoload;
using Dto = WarmachineClient.Api.Dto;

namespace WarmachineClient.Scenes.Campaign;

public partial class CampaignList : Control
{
    private const int PageSize = 20;

    private Button _mainMenuButton = null!;
    private Button _newCampaignButton = null!;
    private ItemList _list = null!;
    private Label _pageLabel = null!;
    private Button _prevButton = null!;
    private Button _nextButton = null!;
    private Label _statusLabel = null!;

    private ApiSettings _apiSettings = null!;
    private CatalogState _catalogState = null!;
    private List<Dto.Campaign> _currentPage = new();
    private int _page = 1;

    public override void _Ready()
    {
        _mainMenuButton = GetNode<Button>("VBoxContainer/TopRow/MainMenuButton");
        _newCampaignButton = GetNode<Button>("VBoxContainer/TopRow/NewCampaignButton");
        _list = GetNode<ItemList>("VBoxContainer/List");
        _pageLabel = GetNode<Label>("VBoxContainer/PageRow/PageLabel");
        _prevButton = GetNode<Button>("VBoxContainer/PageRow/PrevButton");
        _nextButton = GetNode<Button>("VBoxContainer/PageRow/NextButton");
        _statusLabel = GetNode<Label>("VBoxContainer/StatusLabel");
        _apiSettings = GetNode<ApiSettings>("/root/ApiSettings");
        _catalogState = GetNode<CatalogState>("/root/CatalogState");

        _mainMenuButton.Pressed += () => GetTree().ChangeSceneToFile("res://Scenes/Main/MainMenu.tscn");
        _newCampaignButton.Pressed += () =>
        {
            _catalogState.SelectedCampaignId = null;
            GetTree().ChangeSceneToFile("res://Scenes/Campaign/CampaignEditor.tscn");
        };
        _prevButton.Pressed += () => _ = LoadPage(_page - 1);
        _nextButton.Pressed += () => _ = LoadPage(_page + 1);
        _list.ItemActivated += OnCampaignActivated;

        _ = LoadPage(1);
    }

    private async Task LoadPage(int page)
    {
        if (page < 1)
        {
            return;
        }

        _statusLabel.Text = "Loading...";
        try
        {
            var result = await _apiSettings.Client.GetAsync<Dto.PagedResult<Dto.Campaign>>(
                $"/api/campaigns?page={page}&pageSize={PageSize}");
            _page = result.Page;
            _currentPage = result.Items;

            _list.Clear();
            foreach (var campaign in _currentPage)
            {
                _list.AddItem(campaign.Name);
            }

            var totalPages = Math.Max(1, (int)Math.Ceiling(result.TotalCount / (double)PageSize));
            _pageLabel.Text = $"Page {_page} / {totalPages} ({result.TotalCount} total)";
            _prevButton.Disabled = _page <= 1;
            _nextButton.Disabled = _page >= totalPages;
            _statusLabel.Text = _currentPage.Count == 0 ? "No campaigns found." : string.Empty;
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Failed: {ex.Message}";
        }
    }

    private void OnCampaignActivated(long index)
    {
        var campaign = _currentPage[(int)index];
        _catalogState.SelectedCampaignId = campaign.Id;
        GetTree().ChangeSceneToFile("res://Scenes/Campaign/CampaignEditor.tscn");
    }
}
