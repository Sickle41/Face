using System;

namespace WarmachineClient.Api.Dto;

public class CampaignProgress
{
    public Guid Id { get; set; }
    public Guid CampaignId { get; set; }
    public Guid ArmyId { get; set; }
    public int CurrentSequenceOrder { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
