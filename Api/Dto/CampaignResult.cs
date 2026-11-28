using System;

namespace WarmachineClient.Api.Dto;

public class CampaignResult
{
    public Guid Id { get; set; }
    public Guid CampaignProgressId { get; set; }
    public Guid CampaignScenarioId { get; set; }
    public Guid? GameSessionId { get; set; }
    public bool Won { get; set; }
    public DateTime PlayedAt { get; set; }
}
