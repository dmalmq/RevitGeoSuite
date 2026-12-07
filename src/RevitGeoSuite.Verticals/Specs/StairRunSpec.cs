using System;
using System.Collections.Generic;
using RevitGeoSuite.Verticals.Geometry;

namespace RevitGeoSuite.Verticals.Specs;

/// <summary>
/// Revit-API-independent parametric specification of a single stair run (metric, right-handed XY + Z).
/// </summary>
public sealed class StairRunSpec
{
    public StairRunSpec(
        string runId,
        IReadOnlyList<VerticalPoint2D> runPath,
        VerticalPolygon2D footprint,
        double actualRunWidthMeters,
        double baseElevationMeters,
        double topElevationMeters,
        int riserCount,
        double treadDepthMeters,
        bool isMonolithic = false,
        bool isWinder = false,
        bool isCurved = false,
        bool beginsWithRiser = true,
        bool endsWithRiser = true)
    {
        RunId = string.IsNullOrWhiteSpace(runId)
            ? throw new ArgumentException("RunId is required.", nameof(runId))
            : runId;
        RunPath = runPath ?? throw new ArgumentNullException(nameof(runPath));
        Footprint = footprint ?? throw new ArgumentNullException(nameof(footprint));
        ActualRunWidthMeters = actualRunWidthMeters;
        BaseElevationMeters = baseElevationMeters;
        TopElevationMeters = topElevationMeters;
        RiserCount = riserCount;
        TreadDepthMeters = treadDepthMeters;
        IsMonolithic = isMonolithic;
        IsWinder = isWinder;
        IsCurved = isCurved;
        BeginsWithRiser = beginsWithRiser;
        EndsWithRiser = endsWithRiser;
    }

    public string RunId { get; }

    /// <summary>2D polyline/curve samples along climb direction from bottom to top.</summary>
    public IReadOnlyList<VerticalPoint2D> RunPath { get; }

    /// <summary>2D plan footprint polygon (exterior ring + optional holes) in meters.</summary>
    public VerticalPolygon2D Footprint { get; }

    public double ActualRunWidthMeters { get; }

    public double BaseElevationMeters { get; }

    public double TopElevationMeters { get; }

    public int RiserCount { get; }

    public double TreadDepthMeters { get; }

    public bool IsMonolithic { get; }

    public bool IsWinder { get; }

    public bool IsCurved { get; }

    public bool BeginsWithRiser { get; }

    public bool EndsWithRiser { get; }
}
