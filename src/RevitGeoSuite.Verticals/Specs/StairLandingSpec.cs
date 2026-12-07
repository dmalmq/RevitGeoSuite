using System;
using RevitGeoSuite.Verticals.Geometry;

namespace RevitGeoSuite.Verticals.Specs;

/// <summary>
/// Revit-API-independent parametric specification of a stair landing (metric, right-handed XY + Z).
/// </summary>
public sealed class StairLandingSpec
{
    public StairLandingSpec(
        string landingId,
        VerticalPolygon2D footprint,
        double elevationMeters,
        double thicknessMeters = 0.20d)
    {
        LandingId = string.IsNullOrWhiteSpace(landingId)
            ? throw new ArgumentException("LandingId is required.", nameof(landingId))
            : landingId;
        Footprint = footprint ?? throw new ArgumentNullException(nameof(footprint));
        ElevationMeters = elevationMeters;
        ThicknessMeters = thicknessMeters;
    }

    public string LandingId { get; }

    public VerticalPolygon2D Footprint { get; }

    public double ElevationMeters { get; }

    public double ThicknessMeters { get; }
}
