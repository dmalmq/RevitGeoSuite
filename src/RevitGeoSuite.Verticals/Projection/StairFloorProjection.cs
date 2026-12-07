using System;
using System.Collections.Generic;
using RevitGeoSuite.Verticals.Attributes;
using RevitGeoSuite.Verticals.Diagnostics;
using RevitGeoSuite.Verticals.Geometry;
using RevitGeoSuite.Verticals.Topology;

namespace RevitGeoSuite.Verticals.Projection;

/// <summary>
/// A single projected stair polygon (flight, landing, or combined) on a specific floor level with its
/// Shapefile-safe <c>vc_*</c> metadata payload.
/// </summary>
public sealed class ProjectedStairUnit
{
    public ProjectedStairUnit(
        string groupId,
        string? sourceComponentId,
        VerticalUnitRole role,
        VerticalFloorSide side,
        VerticalPolygon2D footprint,
        VerticalCirculationAttributes attributes)
    {
        GroupId = groupId ?? throw new ArgumentNullException(nameof(groupId));
        SourceComponentId = sourceComponentId;
        Role = role;
        Side = side;
        Footprint = footprint ?? throw new ArgumentNullException(nameof(footprint));
        Attributes = attributes ?? throw new ArgumentNullException(nameof(attributes));
    }

    public string GroupId { get; }

    public string? SourceComponentId { get; }

    public VerticalUnitRole Role { get; }

    public VerticalFloorSide Side { get; }

    public VerticalPolygon2D Footprint { get; }

    public VerticalCirculationAttributes Attributes { get; }
}

/// <summary>
/// Per-level projected stair unit polygons, mouth openings, detail linework, and structured diagnostics.
/// </summary>
public sealed class StairFloorProjection
{
    public StairFloorProjection(
        string levelId,
        double levelElevationMeters,
        StairProjectionProfile profile,
        IReadOnlyList<ProjectedStairUnit> units,
        IReadOnlyList<MouthSegment> mouths,
        IReadOnlyList<VerticalSegment2D> riserLines,
        IReadOnlyList<VerticalSegment2D> breakLines,
        IReadOnlyList<DirectionArrow2D> upDirectionArrows,
        IReadOnlyList<VerticalDiagnostic> diagnostics)
    {
        LevelId = levelId ?? throw new ArgumentNullException(nameof(levelId));
        LevelElevationMeters = levelElevationMeters;
        Profile = profile;
        Units = units ?? Array.Empty<ProjectedStairUnit>();
        Mouths = mouths ?? Array.Empty<MouthSegment>();
        RiserLines = riserLines ?? Array.Empty<VerticalSegment2D>();
        BreakLines = breakLines ?? Array.Empty<VerticalSegment2D>();
        UpDirectionArrows = upDirectionArrows ?? Array.Empty<DirectionArrow2D>();
        Diagnostics = diagnostics ?? Array.Empty<VerticalDiagnostic>();
    }

    public string LevelId { get; }

    public double LevelElevationMeters { get; }

    public StairProjectionProfile Profile { get; }

    public IReadOnlyList<ProjectedStairUnit> Units { get; }

    public IReadOnlyList<MouthSegment> Mouths { get; }

    public IReadOnlyList<VerticalSegment2D> RiserLines { get; }

    public IReadOnlyList<VerticalSegment2D> BreakLines { get; }

    public IReadOnlyList<DirectionArrow2D> UpDirectionArrows { get; }

    /// <summary>Primary climb direction arrow for this floor projection, if any run is visible.</summary>
    public DirectionArrow2D? UpDirectionArrow => UpDirectionArrows.Count > 0 ? UpDirectionArrows[0] : null;

    public IReadOnlyList<VerticalDiagnostic> Diagnostics { get; }
}
