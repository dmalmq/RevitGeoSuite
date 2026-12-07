using System;
using System.Collections.Generic;

namespace RevitGeoSuite.Verticals.Specs;

/// <summary>
/// Revit-API-independent parametric specification of a single stair flight assembly spanning two levels.
/// </summary>
public sealed class StairSpec
{
    public StairSpec(
        string groupId,
        string baseLevelId,
        double baseElevationMeters,
        string topLevelId,
        double topElevationMeters,
        IReadOnlyList<StairRunSpec> runs,
        IReadOnlyList<StairLandingSpec>? landings = null,
        StairKind? stairKind = null,
        string? multistoryKey = null)
    {
        GroupId = string.IsNullOrWhiteSpace(groupId)
            ? throw new ArgumentException("GroupId is required.", nameof(groupId))
            : groupId;
        BaseLevelId = string.IsNullOrWhiteSpace(baseLevelId)
            ? throw new ArgumentException("BaseLevelId is required.", nameof(baseLevelId))
            : baseLevelId;
        BaseElevationMeters = baseElevationMeters;
        TopLevelId = string.IsNullOrWhiteSpace(topLevelId)
            ? throw new ArgumentException("TopLevelId is required.", nameof(topLevelId))
            : topLevelId;
        TopElevationMeters = topElevationMeters;
        Runs = runs ?? throw new ArgumentNullException(nameof(runs));
        Landings = landings ?? Array.Empty<StairLandingSpec>();
        StairKind = stairKind;
        MultistoryKey = multistoryKey;
    }

    public string GroupId { get; }

    /// <summary>Optional declared stair kind hint; <see cref="Topology.StairTopologyBuilder"/> classifies from topology.</summary>
    public StairKind? StairKind { get; }

    public string BaseLevelId { get; }

    public double BaseElevationMeters { get; }

    public string TopLevelId { get; }

    public double TopElevationMeters { get; }

    public IReadOnlyList<StairRunSpec> Runs { get; }

    public IReadOnlyList<StairLandingSpec> Landings { get; }

    public string? MultistoryKey { get; }
}
