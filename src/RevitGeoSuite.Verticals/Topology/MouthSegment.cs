using System;
using RevitGeoSuite.Verticals.Geometry;

namespace RevitGeoSuite.Verticals.Topology;

public enum MouthRole
{
    Entry = 0,
    Exit = 1,
    Intermediate = 2,
}

/// <summary>
/// Exact 2D cross-section mouth segment where circulation enters, transitions through, or exits a stair run.
/// </summary>
public sealed class MouthSegment
{
    public MouthSegment(
        string runId,
        VerticalSegment2D segment,
        VerticalPoint2D directionUnit,
        double elevationMeters,
        MouthRole role)
    {
        RunId = runId ?? throw new ArgumentNullException(nameof(runId));
        Segment = segment;
        Midpoint = segment.Midpoint;
        DirectionUnit = directionUnit.Normalized();
        WidthMeters = segment.Length;
        ElevationMeters = elevationMeters;
        Role = role;
    }

    public string RunId { get; }

    public VerticalSegment2D Segment { get; }

    public VerticalPoint2D Midpoint { get; }

    /// <summary>Unit vector pointing along the climb direction at this mouth.</summary>
    public VerticalPoint2D DirectionUnit { get; }

    public double WidthMeters { get; }

    public double ElevationMeters { get; }

    public MouthRole Role { get; }
}
