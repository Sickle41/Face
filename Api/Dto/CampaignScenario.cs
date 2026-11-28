using System;

namespace WarmachineClient.Api.Dto;

public class CampaignScenario
{
    public Guid Id { get; set; }
    public Guid CampaignId { get; set; }
    public Guid ScenarioId { get; set; }
    public Guid MapId { get; set; }
    public int SequenceOrder { get; set; }
    public string MissionName { get; set; } = string.Empty;
}
