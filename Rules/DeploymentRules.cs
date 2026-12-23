using System.Collections.Generic;
using System.Linq;
using Godot;
using WarmachineClient.Api.Dto;

namespace WarmachineClient.Rules;

/// <summary>
/// Matches a session's deployment zones to its participants and checks whether a model's base lies fully
/// inside one. A zone is matched to a participant by <see cref="DeploymentZone.PlayerSlot"/> ==
/// <see cref="GameParticipant.PlayerNumber"/> - zones are map-level and reusable across sessions, so
/// there's no direct foreign-key link to a specific participant. Deliberately matched on PlayerNumber
/// rather than TurnOrder - TurnOrder is initiative/activation order and can be unrelated to which side's
/// deployment zone a participant uses (e.g. a campaign force arriving on an arbitrary round).
/// </summary>
public static class DeploymentRules
{
    public static DeploymentZone? GetZoneForParticipant(GameParticipant participant, IEnumerable<DeploymentZone> zones) =>
        zones.FirstOrDefault(zone => zone.PlayerSlot == participant.PlayerNumber);

    /// <summary>
    /// True if a circle (a model's base) lies entirely within the zone's rectangle. <see cref="DeploymentZone.X"/>/
    /// <see cref="DeploymentZone.Y"/> are the top-left corner (unlike <see cref="TerrainFeature"/>'s center-based
    /// X/Y), matching how <c>DeploymentZoneView</c> already draws it.
    /// </summary>
    public static bool IsFullyInsideZone(Vector2 center, float radiusMm, DeploymentZone zone)
    {
        var halfWidth = (float)zone.Width / 2f;
        var halfHeight = (float)zone.Height / 2f;
        var rectCenter = new Vector2((float)zone.X + halfWidth, (float)zone.Y + halfHeight);

        return Geometry.CircleFullyInsideRect(center, radiusMm, rectCenter, halfWidth, halfHeight);
    }
}
