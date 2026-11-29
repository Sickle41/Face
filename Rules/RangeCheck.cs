using System;
using WarmachineClient.Api.Dto;

namespace WarmachineClient.Rules;

public static class RangeCheck
{
    /// <summary>Raw center-to-center distance, ignoring base size.</summary>
    public static double DistanceInInches(ModelInstance a, ModelInstance b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        var distanceMm = Math.Sqrt(dx * dx + dy * dy);
        return Units.ToInches(distanceMm);
    }

    /// <summary>
    /// Edge-to-edge distance between the two models' bases - what weapon range is actually measured
    /// against under the rules, rather than the raw center-to-center distance.
    /// </summary>
    public static double DistanceInInches(ModelInstance a, UnitDefinition unitA, ModelInstance b, UnitDefinition unitB)
    {
        var centerToCenterMm = Units.ToMm(DistanceInInches(a, b));
        var edgeToEdgeMm = Math.Max(0, centerToCenterMm - Units.BaseRadiusMm(unitA.BaseSize) - Units.BaseRadiusMm(unitB.BaseSize));
        return Units.ToInches(edgeToEdgeMm);
    }
}
