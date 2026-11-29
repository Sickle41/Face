using WarmachineClient.Api.Dto;

namespace WarmachineClient.Rules;

public static class Units
{
    public const float MmPerInch = 25.4f;

    public static double ToInches(double mm) => mm / MmPerInch;

    public static double ToMm(double inches) => inches * MmPerInch;

    /// <summary>Standard tabletop base diameter for each size category, in mm.</summary>
    public static double BaseDiameterMm(BaseSize baseSize) => baseSize switch
    {
        BaseSize.Small => 30,
        BaseSize.Medium => 40,
        BaseSize.Large => 50,
        BaseSize.ExtraLarge => 80,
        BaseSize.Huge => 120,
        _ => 40
    };

    public static double BaseRadiusMm(BaseSize baseSize) => BaseDiameterMm(baseSize) / 2.0;
}
