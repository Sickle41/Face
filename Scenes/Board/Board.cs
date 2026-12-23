using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WarmachineClient.Autoload;
using WarmachineClient.Api.Dto;
using WarmachineClient.Rules;

namespace WarmachineClient.Scenes.Board;

public partial class Board : Node2D
{
    [Signal]
    public delegate void SelectionChangedEventHandler();

    [Signal]
    public delegate void BoardStateChangedEventHandler();

    public const float PixelsPerUnit = 0.5f;

    private static readonly PackedScene TerrainFeatureScene =
        GD.Load<PackedScene>("res://Scenes/Board/TerrainFeatureView.tscn");
    private static readonly PackedScene DeploymentZoneScene =
        GD.Load<PackedScene>("res://Scenes/Board/DeploymentZoneView.tscn");
    private static readonly PackedScene ModelInstanceScene =
        GD.Load<PackedScene>("res://Scenes/Board/ModelInstanceView.tscn");

    private static readonly Color[] ParticipantColors =
    {
        new(0.85f, 0.2f, 0.2f),
        new(0.2f, 0.4f, 0.85f),
        new(0.2f, 0.75f, 0.3f),
        new(0.85f, 0.75f, 0.2f)
    };

    private Polygon2D _background = null!;
    private Camera2D _camera = null!;
    private Node2D _features = null!;
    private Node2D _models = null!;
    private ApiSettings _apiSettings = null!;

    private GameSession? _session;
    private List<GameParticipant> _participants = new();
    private readonly Dictionary<Guid, ArmyEntry> _entriesById = new();
    private readonly Dictionary<Guid, UnitDefinition> _unitsById = new();
    private readonly Dictionary<Guid, Color> _armyColors = new();
    private readonly Dictionary<Guid, string> _armyNames = new();
    private List<ModelInstance> _modelInstances = new();
    private readonly Dictionary<Guid, string> _modelDesignations = new();
    private List<TerrainFeature> _terrain = new();
    private List<DeploymentZone> _zones = new();
    private ModelInstanceView? _selectedModelView;
    private Guid? _movementAllowanceModelId;
    private float _movementAllowanceMaxMm;

    public Guid? SelectedModelInstanceId => _selectedModelView?.ModelId;
    public GameSession? Session => _session;
    public IReadOnlyList<GameParticipant> Participants => _participants;
    public IReadOnlyList<ModelInstance> ModelInstances => _modelInstances;
    public IReadOnlyList<TerrainFeature> Terrain => _terrain;
    public IReadOnlyList<DeploymentZone> DeploymentZones => _zones;

    public override void _Ready()
    {
        _background = GetNode<Polygon2D>("Background");
        _camera = GetNode<Camera2D>("Camera");
        _features = GetNode<Node2D>("Features");
        _models = GetNode<Node2D>("Models");
        _apiSettings = GetNode<ApiSettings>("/root/ApiSettings");
    }

    public async Task LoadMap(Guid mapId)
    {
        var map = await _apiSettings.Client.GetAsync<Map>($"/api/maps/{mapId}");
        ApplyMap(map);

        var terrain = await _apiSettings.Client.GetAsync<List<TerrainFeature>>($"/api/maps/{mapId}/terrain");
        var zones = await _apiSettings.Client.GetAsync<List<DeploymentZone>>($"/api/maps/{mapId}/deployment-zones");
        _terrain = terrain;
        _zones = zones;
        ApplyFeatures(terrain, zones);
    }

    public async Task LoadSession(Guid sessionId)
    {
        _session = await _apiSettings.Client.GetAsync<GameSession>($"/api/sessions/{sessionId}");
        await LoadMap(_session.MapId);

        _participants = await _apiSettings.Client.GetAsync<List<GameParticipant>>(
            $"/api/sessions/{sessionId}/participants");

        _entriesById.Clear();
        _unitsById.Clear();
        _armyColors.Clear();
        _armyNames.Clear();

        var colorIndex = 0;
        foreach (var participant in _participants)
        {
            _armyColors[participant.ArmyId] = ParticipantColors[colorIndex % ParticipantColors.Length];
            colorIndex++;

            if (!_armyNames.ContainsKey(participant.ArmyId))
            {
                var army = await _apiSettings.Client.GetAsync<WarmachineClient.Api.Dto.Army>(
                    $"/api/armies/{participant.ArmyId}");
                _armyNames[participant.ArmyId] = army.Name;
            }

            var entries = await _apiSettings.Client.GetAsync<List<ArmyEntry>>(
                $"/api/armies/{participant.ArmyId}/entries");
            foreach (var entry in entries)
            {
                _entriesById[entry.Id] = entry;

                if (!_unitsById.ContainsKey(entry.UnitDefinitionId))
                {
                    var unit = await _apiSettings.Client.GetAsync<UnitDefinition>(
                        $"/api/units/{entry.UnitDefinitionId}");
                    _unitsById[entry.UnitDefinitionId] = unit;
                }
            }
        }

        await RefreshModels();
    }

    public async Task SpawnMissingModels()
    {
        if (_session is null)
        {
            return;
        }

        var spawnIndex = 0;
        foreach (var participant in _participants)
        {
            var zone = DeploymentRules.GetZoneForParticipant(participant, _zones);
            var zoneSpawnIndex = 0;

            var entries = _entriesById.Values.Where(e => e.ArmyId == participant.ArmyId);
            foreach (var entry in entries)
            {
                var existingCount = _modelInstances.Count(m => m.ArmyEntryId == entry.Id);
                var missing = entry.Quantity - existingCount;
                if (missing <= 0 || !_unitsById.TryGetValue(entry.UnitDefinitionId, out var unit))
                {
                    continue;
                }

                for (var i = 0; i < missing; i++)
                {
                    var damageGrid = unit.DamageColumns
                        .Select(column => new DamageColumnState { Name = column.Name, BoxesFilled = 0 })
                        .ToList();

                    double x, y;
                    if (zone is not null)
                    {
                        var radiusMm = (float)Units.BaseRadiusMm(unit.BaseSize);
                        (x, y) = GetZoneGridPosition(zone, zoneSpawnIndex, radiusMm);
                        zoneSpawnIndex++;
                    }
                    else
                    {
                        x = 100 + spawnIndex % 6 * 150;
                        y = 100 + spawnIndex / 6 * 150;
                        spawnIndex++;
                    }

                    await _apiSettings.Client.PostAsync<ModelInstance>(
                        $"/api/sessions/{_session.Id}/models", new
                        {
                            armyEntryId = entry.Id,
                            x,
                            y,
                            facing = 0,
                            damageTaken = 0,
                            isDestroyed = false,
                            statusEffects = new List<StatusEffect>(),
                            damageGrid
                        });
                }
            }
        }

        await RefreshModels();
    }

    private static (double X, double Y) GetZoneGridPosition(DeploymentZone zone, int index, float radiusMm)
    {
        var cellSize = Math.Max(radiusMm * 2 + 10f, 20f);
        var columns = Math.Max(1, (int)(zone.Width / cellSize));
        var col = index % columns;
        var row = index / columns;

        var maxX = Math.Max(zone.Width - cellSize / 2, cellSize / 2);
        var maxY = Math.Max(zone.Height - cellSize / 2, cellSize / 2);
        var x = zone.X + Math.Min(col * cellSize + cellSize / 2, maxX);
        var y = zone.Y + Math.Min(row * cellSize + cellSize / 2, maxY);
        return (x, y);
    }

    public async Task ResetModels()
    {
        if (_session is null)
        {
            return;
        }

        foreach (var model in _modelInstances.ToList())
        {
            await _apiSettings.Client.DeleteAsync($"/api/models/{model.Id}");
        }

        await RefreshModels();
        await SpawnMissingModels();
    }

    public async Task RefreshModels()
    {
        if (_session is null)
        {
            return;
        }

        _modelInstances = await _apiSettings.Client.GetAsync<List<ModelInstance>>(
            $"/api/sessions/{_session.Id}/models");
        ComputeModelDesignations();

        foreach (var child in _models.GetChildren())
        {
            _models.RemoveChild(child);
            child.QueueFree();
        }

        _selectedModelView = null;
        EmitSignal(SignalName.SelectionChanged);

        foreach (var model in _modelInstances)
        {
            if (model.IsDestroyed)
            {
                continue;
            }

            if (!_entriesById.TryGetValue(model.ArmyEntryId, out var entry) ||
                !_unitsById.TryGetValue(entry.UnitDefinitionId, out var unit))
            {
                continue;
            }

            var color = _armyColors.TryGetValue(entry.ArmyId, out var armyColor) ? armyColor : Colors.Gray;
            var view = ModelInstanceScene.Instantiate<ModelInstanceView>();
            _models.AddChild(view);
            view.SetModel(model, unit, color, GetModelDesignation(model.Id), this);
            view.Connect(ModelInstanceView.SignalName.Selected, Callable.From<ModelInstanceView>(OnModelViewSelected));
        }

        EmitSignal(SignalName.BoardStateChanged);
    }

    public async Task RefreshSession()
    {
        if (_session is null)
        {
            return;
        }

        _session = await _apiSettings.Client.GetAsync<GameSession>($"/api/sessions/{_session.Id}");
        EmitSignal(SignalName.BoardStateChanged);
    }

    public async Task RefreshParticipants()
    {
        if (_session is null)
        {
            return;
        }

        _participants = await _apiSettings.Client.GetAsync<List<GameParticipant>>(
            $"/api/sessions/{_session.Id}/participants");
        EmitSignal(SignalName.BoardStateChanged);
    }

    public string GetArmyName(Guid armyId) => _armyNames.TryGetValue(armyId, out var name) ? name : "Unknown";

    public string GetModelDesignation(Guid modelId) =>
        _modelDesignations.TryGetValue(modelId, out var designation) ? designation : "?";

    public string GetModelLabel(Guid modelId)
    {
        var model = _modelInstances.FirstOrDefault(m => m.Id == modelId);
        if (model is null ||
            !_entriesById.TryGetValue(model.ArmyEntryId, out var entry) ||
            !_unitsById.TryGetValue(entry.UnitDefinitionId, out var unit))
        {
            return "Unknown";
        }

        return $"{GetArmyName(entry.ArmyId)}: {unit.Name} {GetModelDesignation(modelId)}";
    }

    private void ComputeModelDesignations()
    {
        _modelDesignations.Clear();

        var entryGroups = _entriesById.Values.GroupBy(e => (e.ArmyId, e.UnitDefinitionId));

        foreach (var group in entryGroups)
        {
            var orderedEntries = group.OrderBy(e => e.Id).ToList();
            for (var entryIndex = 0; entryIndex < orderedEntries.Count; entryIndex++)
            {
                var entry = orderedEntries[entryIndex];
                var entryNumber = entryIndex + 1;

                var modelsInEntry = _modelInstances
                    .Where(m => m.ArmyEntryId == entry.Id)
                    .OrderBy(m => m.CreatedAt)
                    .ToList();

                for (var modelIndex = 0; modelIndex < modelsInEntry.Count; modelIndex++)
                {
                    var letter = entry.Quantity > 1 ? ((char)('A' + modelIndex)).ToString() : string.Empty;
                    _modelDesignations[modelsInEntry[modelIndex].Id] = $"{entryNumber}{letter}";
                }
            }
        }
    }

    private void OnModelViewSelected(ModelInstanceView view)
    {
        if (_selectedModelView == view)
        {
            return;
        }

        _selectedModelView?.SetSelected(false);
        _selectedModelView = view;
        _selectedModelView.SetSelected(true);
        EmitSignal(SignalName.SelectionChanged);
    }

    public void SetMovementAllowance(Guid modelId, float maxDistanceMm)
    {
        _movementAllowanceModelId = modelId;
        _movementAllowanceMaxMm = maxDistanceMm;
    }

    public void ClearMovementAllowance() => _movementAllowanceModelId = null;

    public bool TryGetMovementAllowance(Guid modelId, out float maxDistanceMm)
    {
        maxDistanceMm = _movementAllowanceMaxMm;
        return _movementAllowanceModelId == modelId;
    }

    public void SelectModel(Guid modelId)
    {
        var view = _models.GetChildren().OfType<ModelInstanceView>().FirstOrDefault(v => v.ModelId == modelId);
        if (view is null)
        {
            return;
        }

        _selectedModelView?.SetSelected(false);
        _selectedModelView = view;
        _selectedModelView.SetSelected(true);
        EmitSignal(SignalName.SelectionChanged);
    }

    public (ModelInstance Model, UnitDefinition Unit, string ArmyName)? GetSelectedModelDetails()
    {
        return _selectedModelView is null ? null : GetModelDetails(_selectedModelView.ModelId);
    }

    public (ModelInstance Model, UnitDefinition Unit, string ArmyName)? GetModelDetails(Guid modelId)
    {
        var model = _modelInstances.FirstOrDefault(m => m.Id == modelId);
        if (model is null ||
            !_entriesById.TryGetValue(model.ArmyEntryId, out var entry) ||
            !_unitsById.TryGetValue(entry.UnitDefinitionId, out var unit))
        {
            return null;
        }

        var armyName = _armyNames.TryGetValue(entry.ArmyId, out var name) ? name : "Unknown";
        return (model, unit, armyName);
    }

    public async Task RemoveSelectedModel()
    {
        if (_selectedModelView is null)
        {
            return;
        }

        var modelId = _selectedModelView.ModelId;
        await _apiSettings.Client.DeleteAsync($"/api/models/{modelId}");
        await RefreshModels();
    }

    public GameParticipant? GetParticipantForModel(Guid modelId)
    {
        var model = _modelInstances.FirstOrDefault(m => m.Id == modelId);
        if (model is null || !_entriesById.TryGetValue(model.ArmyEntryId, out var entry))
        {
            return null;
        }

        return _participants.FirstOrDefault(p => p.ArmyId == entry.ArmyId);
    }

    public IEnumerable<ModelInstance> GetModelsForParticipant(Guid participantId)
    {
        var participant = _participants.FirstOrDefault(p => p.Id == participantId);
        if (participant is null)
        {
            return Enumerable.Empty<ModelInstance>();
        }

        return _modelInstances.Where(m =>
            !m.IsDestroyed &&
            _entriesById.TryGetValue(m.ArmyEntryId, out var entry) &&
            entry.ArmyId == participant.ArmyId);
    }

    public IEnumerable<ModelInstance> GetEnemyModelsFor(Guid participantId)
    {
        var participant = _participants.FirstOrDefault(p => p.Id == participantId);
        if (participant is null)
        {
            return Enumerable.Empty<ModelInstance>();
        }

        return _modelInstances.Where(m =>
            !m.IsDestroyed &&
            _entriesById.TryGetValue(m.ArmyEntryId, out var entry) &&
            entry.ArmyId != participant.ArmyId);
    }

    public async Task MoveModelAsync(Guid modelId, double x, double y, double facing)
    {
        await _apiSettings.Client.PatchAsync($"/api/models/{modelId}/position", new { x, y, facing });
        await RefreshModels();
    }

    public IEnumerable<(ModelInstance Model, UnitDefinition Unit)> GetOtherModelDetails(Guid excludeModelId)
    {
        foreach (var model in _modelInstances)
        {
            if (model.IsDestroyed || model.Id == excludeModelId)
            {
                continue;
            }

            if (_entriesById.TryGetValue(model.ArmyEntryId, out var entry) &&
                _unitsById.TryGetValue(entry.UnitDefinitionId, out var unit))
            {
                yield return (model, unit);
            }
        }
    }

    private void ApplyFeatures(List<TerrainFeature> terrain, List<DeploymentZone> zones)
    {
        foreach (var child in _features.GetChildren())
        {
            child.QueueFree();
        }

        foreach (var feature in terrain)
        {
            var view = TerrainFeatureScene.Instantiate<TerrainFeatureView>();
            _features.AddChild(view);
            view.SetFeature(feature);
        }

        foreach (var zone in zones)
        {
            var view = DeploymentZoneScene.Instantiate<DeploymentZoneView>();
            _features.AddChild(view);
            view.SetZone(zone);
        }
    }

    private void ApplyMap(Map map)
    {
        var width = (float)map.Width * PixelsPerUnit;
        var height = (float)map.Height * PixelsPerUnit;

        _background.Polygon = new[]
        {
            new Vector2(0, 0),
            new Vector2(width, 0),
            new Vector2(width, height),
            new Vector2(0, height),
        };

        _camera.LimitLeft = 0;
        _camera.LimitTop = 0;
        _camera.LimitRight = (int)width;
        _camera.LimitBottom = (int)height;
        _camera.Position = new Vector2(width / 2f, height / 2f);
    }
}
